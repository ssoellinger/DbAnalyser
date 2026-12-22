using System.Text.RegularExpressions;
using DbAnalyser.Models.Relationships;
using DbAnalyser.Models.Schema;
using DbAnalyser.Providers;

namespace DbAnalyser.Analyzers;

public partial class RelationshipAnalyzer : IAnalyzer
{
    public string Name => "relationships";

    public async Task AnalyzeAsync(AnalysisContext context, AnalysisResult result, CancellationToken ct = default)
    {
        if (result.Schema is null)
            throw new InvalidOperationException("Schema analysis must run before relationship analysis.");

        var map = new RelationshipMap();

        // Collect all explicit FKs
        foreach (var table in result.Schema.Tables)
        {
            map.ExplicitRelationships.AddRange(table.ForeignKeys);
        }

        // Detect implicit relationships by naming convention
        map.ImplicitRelationships = DetectImplicitRelationships(result.Schema.Tables, map.ExplicitRelationships);

        // Get view/sproc -> table dependencies from both sources and merge
        var depRows = await context.CatalogQueries.GetObjectDependenciesAsync(context.Provider, ct);
        var sysDeps = depRows.Select(r => new ObjectDependency(
            r.FromSchema, r.FromName, r.FromType,
            r.ToSchema, r.ToName, r.ToType, r.ToDatabase,
            DetectedVia: "sys.sql_expression_dependencies")).ToList();
        var parsedDeps = ParseViewDependencies(result.Schema, context.ProviderType);
        var synonymDeps = ResolveSynonymDependencies(result.Schema);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        map.ViewDependencies = [];
        foreach (var dep in sysDeps.Concat(parsedDeps).Concat(synonymDeps))
        {
            var key = $"{dep.FromSchema}.{dep.FromName}->{dep.ToFullName}";
            if (seen.Add(key))
                map.ViewDependencies.Add(dep);
        }

        // Build dependency graph (tables + views)
        map.Dependencies = BuildDependencyGraph(result.Schema, map.ExplicitRelationships, map.ViewDependencies);

        result.Relationships = map;
    }

    private List<ImplicitRelationship> DetectImplicitRelationships(
        List<TableInfo> tables,
        List<ForeignKeyInfo> explicitFks)
    {
        var implicit_ = new List<ImplicitRelationship>();

        // Build lookup of table names to their PK column info
        var tablePkLookup = new Dictionary<string, (string Schema, string Table, string PkColumn, ColumnInfo PkColumnInfo)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var table in tables)
        {
            var pk = table.Columns.FirstOrDefault(c => c.IsPrimaryKey);
            if (pk is not null)
            {
                tablePkLookup[table.TableName] = (table.SchemaName, table.TableName, pk.Name, pk);
            }
        }

        // Build set of existing FK relationships for deduplication
        var existingFks = explicitFks
            .Select(fk => $"{fk.FromSchema}.{fk.FromTable}.{fk.FromColumn}->{fk.ToSchema}.{fk.ToTable}.{fk.ToColumn}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var table in tables)
        {
            foreach (var column in table.Columns)
            {
                if (column.IsPrimaryKey) continue;

                var match = TryMatchColumnToTable(column.Name, tablePkLookup);
                if (match is null) continue;

                // Type compatibility check
                var typeResult = CheckTypeCompatibility(column, match.Value.PkColumnInfo);
                if (typeResult == TypeCompatibility.Mismatch) continue;

                var confidence = match.Value.Confidence;

                // Reduce confidence for compatible-but-not-exact type matches
                if (typeResult == TypeCompatibility.Compatible)
                    confidence -= 0.1;

                // Confidence modifiers based on column properties
                var hasIndex = table.Indexes.Any(idx =>
                    idx.Columns.Count > 0 &&
                    string.Equals(idx.Columns[0], column.Name, StringComparison.OrdinalIgnoreCase));
                if (hasIndex) confidence += 0.05;

                if (column.IsNullable)
                    confidence -= 0.05;
                else
                    confidence += 0.05;

                // Cap at 0.95
                confidence = Math.Min(confidence, 0.95);

                var key = $"{table.SchemaName}.{table.TableName}.{column.Name}->{match.Value.Schema}.{match.Value.Table}.{match.Value.PkColumn}";
                if (existingFks.Contains(key)) continue;

                // Don't suggest self-references through naming convention
                if (string.Equals(table.TableName, match.Value.Table, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(column.Name, match.Value.PkColumn, StringComparison.OrdinalIgnoreCase))
                    continue;

                implicit_.Add(new ImplicitRelationship(
                    FromSchema: table.SchemaName,
                    FromTable: table.TableName,
                    FromColumn: column.Name,
                    ToSchema: match.Value.Schema,
                    ToTable: match.Value.Table,
                    ToColumn: match.Value.PkColumn,
                    Confidence: confidence,
                    Reason: match.Value.Reason));
            }
        }

        return implicit_;
    }

    private enum TypeCompatibility { Exact, Compatible, Mismatch }

    private static TypeCompatibility CheckTypeCompatibility(ColumnInfo candidate, ColumnInfo pkColumn)
    {
        var candidateType = candidate.DataType.ToUpperInvariant();
        var pkType = pkColumn.DataType.ToUpperInvariant();

        if (string.Equals(candidateType, pkType, StringComparison.OrdinalIgnoreCase))
            return TypeCompatibility.Exact;

        // Compatible integer promotions
        var intTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "TINYINT", "SMALLINT", "INT", "BIGINT" };
        if (intTypes.Contains(candidateType) && intTypes.Contains(pkType))
            return TypeCompatibility.Compatible;

        // Compatible string types
        var stringTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "CHAR", "VARCHAR", "NCHAR", "NVARCHAR" };
        if (stringTypes.Contains(candidateType) && stringTypes.Contains(pkType))
            return TypeCompatibility.Compatible;

        // Compatible decimal types
        var decimalTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "DECIMAL", "NUMERIC", "FLOAT", "REAL", "MONEY", "SMALLMONEY" };
        if (decimalTypes.Contains(candidateType) && decimalTypes.Contains(pkType))
            return TypeCompatibility.Compatible;

        // UNIQUEIDENTIFIER is only compatible with itself (already covered by exact match)
        return TypeCompatibility.Mismatch;
    }

    private static readonly string[] PrefixesToStrip =
        ["Ref", "Fk", "Source", "Target", "Parent", "Child"];

    private (string Schema, string Table, string PkColumn, ColumnInfo PkColumnInfo, double Confidence, string Reason)?
        TryMatchColumnToTable(
            string columnName,
            Dictionary<string, (string Schema, string Table, string PkColumn, ColumnInfo PkColumnInfo)> tablePkLookup)
    {
        // Pattern 1 (90%): Column named "TableNameId" or "TableName_Id"
        foreach (var (tableName, info) in tablePkLookup)
        {
            if (string.Equals(columnName, $"{tableName}Id", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(columnName, $"{tableName}_Id", StringComparison.OrdinalIgnoreCase))
            {
                return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.9,
                    $"Column name '{columnName}' matches pattern '{{TableName}}Id'");
            }

            // Pattern 2 (80%): Singular form match (e.g., column "CategoryId" -> table "Categories")
            if (tableName.EndsWith("s", StringComparison.OrdinalIgnoreCase))
            {
                var singular = tableName[..^1];
                if (string.Equals(columnName, $"{singular}Id", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(columnName, $"{singular}_Id", StringComparison.OrdinalIgnoreCase))
                {
                    return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.8,
                        $"Column name '{columnName}' matches singular form of table '{tableName}'");
                }
            }
        }

        // Pattern 3 (70%): Column named "FK_Something"
        if (columnName.StartsWith("FK_", StringComparison.OrdinalIgnoreCase))
        {
            var remainder = columnName[3..];
            if (tablePkLookup.TryGetValue(remainder, out var info))
            {
                return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.7,
                    $"Column name '{columnName}' has FK_ prefix matching table '{remainder}'");
            }
        }

        // Pattern 4 (85%): Column named "TableNameID" (all-caps ID variant)
        foreach (var (tableName, info) in tablePkLookup)
        {
            if (string.Equals(columnName, $"{tableName}ID", StringComparison.Ordinal))
            {
                return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.85,
                    $"Column name '{columnName}' matches pattern '{{TableName}}ID'");
            }

            // Also try singular form
            if (tableName.EndsWith("s", StringComparison.OrdinalIgnoreCase))
            {
                var singular = tableName[..^1];
                if (string.Equals(columnName, $"{singular}ID", StringComparison.Ordinal))
                {
                    return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.85,
                        $"Column name '{columnName}' matches singular form of table '{tableName}' (ID variant)");
                }
            }
        }

        // Pattern 5 (75%): Column ends with Id/_Id and prefix matches a table after stripping common prefixes
        foreach (var prefix in PrefixesToStrip)
        {
            if (columnName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                columnName.Length > prefix.Length)
            {
                var stripped = columnName[prefix.Length..];
                // Try "StrippedId" -> table "Stripped"
                if (stripped.EndsWith("Id", StringComparison.OrdinalIgnoreCase) ||
                    stripped.EndsWith("_Id", StringComparison.OrdinalIgnoreCase))
                {
                    var candidate = stripped.EndsWith("_Id", StringComparison.OrdinalIgnoreCase)
                        ? stripped[..^3]
                        : stripped[..^2];

                    if (tablePkLookup.TryGetValue(candidate, out var info))
                    {
                        return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.75,
                            $"Column name '{columnName}' matches table '{candidate}' after stripping prefix '{prefix}'");
                    }

                    // Also try plural form
                    if (tablePkLookup.TryGetValue($"{candidate}s", out info))
                    {
                        return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.75,
                            $"Column name '{columnName}' matches table '{info.Table}' after stripping prefix '{prefix}'");
                    }
                }
            }
        }

        // Pattern 6 (70%): Column named "TableNameKey" or "TableName_Key"
        foreach (var (tableName, info) in tablePkLookup)
        {
            if (string.Equals(columnName, $"{tableName}Key", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(columnName, $"{tableName}_Key", StringComparison.OrdinalIgnoreCase))
            {
                return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.7,
                    $"Column name '{columnName}' matches pattern '{{TableName}}Key'");
            }

            // Also try singular form
            if (tableName.EndsWith("s", StringComparison.OrdinalIgnoreCase))
            {
                var singular = tableName[..^1];
                if (string.Equals(columnName, $"{singular}Key", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(columnName, $"{singular}_Key", StringComparison.OrdinalIgnoreCase))
                {
                    return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.7,
                        $"Column name '{columnName}' matches singular form of table '{tableName}' (Key variant)");
                }
            }
        }

        // Pattern 7 (65%): Column named "TableNameNo", "TableNameNumber", or "TableNameCode"
        foreach (var (tableName, info) in tablePkLookup)
        {
            var namesToTry = new[] { tableName };
            if (tableName.EndsWith("s", StringComparison.OrdinalIgnoreCase))
                namesToTry = [tableName, tableName[..^1]];

            foreach (var name in namesToTry)
            {
                if (string.Equals(columnName, $"{name}No", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(columnName, $"{name}Number", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(columnName, $"{name}Code", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(columnName, $"{name}_No", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(columnName, $"{name}_Number", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(columnName, $"{name}_Code", StringComparison.OrdinalIgnoreCase))
                {
                    return (info.Schema, info.Table, info.PkColumn, info.PkColumnInfo, 0.65,
                        $"Column name '{columnName}' matches pattern '{{TableName}}No/Number/Code' for table '{tableName}'");
                }
            }
        }

        return null;
    }

    private List<TableDependency> BuildDependencyGraph(
        DatabaseSchema schema,
        List<ForeignKeyInfo> fks,
        List<ObjectDependency> viewDeps)
    {
        var deps = new Dictionary<string, TableDependency>(StringComparer.OrdinalIgnoreCase);

        // Initialize all tables
        foreach (var table in schema.Tables)
        {
            deps[table.FullName] = new TableDependency
            {
                SchemaName = table.SchemaName,
                TableName = table.TableName,
                ObjectType = "Table"
            };
        }

        // Initialize views
        foreach (var view in schema.Views)
        {
            deps[view.FullName] = new TableDependency
            {
                SchemaName = view.SchemaName,
                TableName = view.ViewName,
                ObjectType = "View"
            };
        }

        // Initialize stored procedures
        foreach (var sp in schema.StoredProcedures)
        {
            deps[sp.FullName] = new TableDependency
            {
                SchemaName = sp.SchemaName,
                TableName = sp.ProcedureName,
                ObjectType = "Procedure"
            };
        }

        // Initialize functions
        foreach (var fn in schema.Functions)
        {
            deps[fn.FullName] = new TableDependency
            {
                SchemaName = fn.SchemaName,
                TableName = fn.FunctionName,
                ObjectType = "Function"
            };
        }

        // Initialize triggers
        foreach (var tr in schema.Triggers)
        {
            deps[tr.FullName] = new TableDependency
            {
                SchemaName = tr.SchemaName,
                TableName = tr.TriggerName,
                ObjectType = "Trigger"
            };
        }

        // Initialize synonyms
        foreach (var syn in schema.Synonyms)
        {
            deps[syn.FullName] = new TableDependency
            {
                SchemaName = syn.SchemaName,
                TableName = syn.SynonymName,
                ObjectType = "Synonym"
            };
        }

        // Initialize jobs
        foreach (var job in schema.Jobs)
        {
            var key = $"job.{job.JobName}";
            deps[key] = new TableDependency
            {
                SchemaName = "job",
                TableName = job.JobName,
                ObjectType = "Job"
            };
        }

        // Build direct relationships from FKs
        foreach (var fk in fks)
        {
            var from = $"{fk.FromSchema}.{fk.FromTable}";
            var to = $"{fk.ToSchema}.{fk.ToTable}";

            if (deps.TryGetValue(from, out var fromDep) && !fromDep.DependsOn.Contains(to, StringComparer.OrdinalIgnoreCase))
                fromDep.DependsOn.Add(to);

            if (deps.TryGetValue(to, out var toDep) && !toDep.ReferencedBy.Contains(from, StringComparer.OrdinalIgnoreCase))
                toDep.ReferencedBy.Add(from);
        }

        // Add object dependencies (views, sprocs, functions)
        foreach (var vd in viewDeps)
        {
            var from = $"{vd.FromSchema}.{vd.FromName}";
            var to = vd.ToFullName;

            // Create placeholder node for cross-database targets
            if (vd.IsCrossDatabase && !deps.ContainsKey(to))
            {
                deps[to] = new TableDependency
                {
                    SchemaName = vd.ToSchema,
                    TableName = vd.ToName,
                    ObjectType = "External",
                    ExternalDatabase = vd.ToDatabase
                };
            }

            if (deps.TryGetValue(from, out var fromDep) && !fromDep.DependsOn.Contains(to, StringComparer.OrdinalIgnoreCase))
                fromDep.DependsOn.Add(to);

            if (deps.TryGetValue(to, out var toDep) && !toDep.ReferencedBy.Contains(from, StringComparer.OrdinalIgnoreCase))
                toDep.ReferencedBy.Add(from);
        }

        // Compute transitive impact (BFS: all objects reachable via ReferencedBy chains)
        foreach (var dep in deps.Values)
        {
            dep.TransitiveImpact = ComputeTransitiveImpact(dep.FullName, deps);
        }

        return deps.Values
            .OrderByDescending(d => d.ImportanceScore)
            .ToList();
    }

    internal static List<string> ComputeTransitiveImpact(
        string tableName,
        Dictionary<string, TableDependency> deps)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        // Seed with direct dependents
        if (deps.TryGetValue(tableName, out var root))
        {
            foreach (var child in root.ReferencedBy)
                queue.Enqueue(child);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current)) continue;

            if (deps.TryGetValue(current, out var dep))
            {
                foreach (var child in dep.ReferencedBy)
                {
                    if (!visited.Contains(child))
                        queue.Enqueue(child);
                }
            }
        }

        return visited.Order().ToList();
    }

    private List<ObjectDependency> ParseViewDependencies(DatabaseSchema schema, string providerType)
    {
        // PostgreSQL only records what views use, so for its functions the source code is all there is
        IEnumerable<(string Schema, string Name, string Type, string? Database, string Via)> ExtractCalls(
            string definition, Dictionary<string, (string Schema, string Name, string Type)> known) => providerType == "postgresql"
                ? ExtractExecReferences(definition, known).Concat(ExtractPostgreSqlReferences(definition, known))
                : ExtractExecReferences(definition, known);

        var result = new List<ObjectDependency>();
        var currentDb = schema.DatabaseName;

        // Build lookup of known object names (tables, views, sprocs, functions)
        var knownObjects = new Dictionary<string, (string Schema, string Name, string Type)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var t in schema.Tables)
        {
            knownObjects[t.TableName] = (t.SchemaName, t.TableName, "Table");
            knownObjects[t.FullName] = (t.SchemaName, t.TableName, "Table");
            knownObjects[$"[{t.SchemaName}].[{t.TableName}]"] = (t.SchemaName, t.TableName, "Table");
            knownObjects[$"[{t.TableName}]"] = (t.SchemaName, t.TableName, "Table");
        }

        foreach (var v in schema.Views)
        {
            knownObjects[v.ViewName] = (v.SchemaName, v.ViewName, "View");
            knownObjects[v.FullName] = (v.SchemaName, v.ViewName, "View");
            knownObjects[$"[{v.SchemaName}].[{v.ViewName}]"] = (v.SchemaName, v.ViewName, "View");
            knownObjects[$"[{v.ViewName}]"] = (v.SchemaName, v.ViewName, "View");
        }

        foreach (var sp in schema.StoredProcedures)
        {
            knownObjects[sp.ProcedureName] = (sp.SchemaName, sp.ProcedureName, "Procedure");
            knownObjects[sp.FullName] = (sp.SchemaName, sp.ProcedureName, "Procedure");
            knownObjects[$"[{sp.SchemaName}].[{sp.ProcedureName}]"] = (sp.SchemaName, sp.ProcedureName, "Procedure");
            knownObjects[$"[{sp.ProcedureName}]"] = (sp.SchemaName, sp.ProcedureName, "Procedure");
        }

        foreach (var fn in schema.Functions)
        {
            knownObjects[fn.FunctionName] = (fn.SchemaName, fn.FunctionName, "Function");
            knownObjects[fn.FullName] = (fn.SchemaName, fn.FunctionName, "Function");
            knownObjects[$"[{fn.SchemaName}].[{fn.FunctionName}]"] = (fn.SchemaName, fn.FunctionName, "Function");
            knownObjects[$"[{fn.FunctionName}]"] = (fn.SchemaName, fn.FunctionName, "Function");
        }

        foreach (var syn in schema.Synonyms)
        {
            knownObjects[syn.SynonymName] = (syn.SchemaName, syn.SynonymName, "Synonym");
            knownObjects[syn.FullName] = (syn.SchemaName, syn.SynonymName, "Synonym");
            knownObjects[$"[{syn.SchemaName}].[{syn.SynonymName}]"] = (syn.SchemaName, syn.SynonymName, "Synonym");
            knownObjects[$"[{syn.SynonymName}]"] = (syn.SchemaName, syn.SynonymName, "Synonym");
        }

        // Parse view definitions
        foreach (var view in schema.Views)
        {
            if (string.IsNullOrWhiteSpace(view.Definition)) continue;

            var refs = ExtractTableReferences(view.Definition, knownObjects, currentDb);
            var execRefs = ExtractCalls(view.Definition, knownObjects);
            foreach (var (refSchema, refName, refType, refDb, via) in refs.Concat(execRefs))
            {
                if (refDb is null
                    && string.Equals(refName, view.ViewName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(refSchema, view.SchemaName, StringComparison.OrdinalIgnoreCase))
                    continue;

                result.Add(new ObjectDependency(
                    FromSchema: view.SchemaName,
                    FromName: view.ViewName,
                    FromType: "View",
                    ToSchema: refSchema,
                    ToName: refName,
                    ToType: refType,
                    ToDatabase: refDb,
                    DetectedVia: via));
            }
        }

        // Parse stored procedure definitions
        foreach (var sp in schema.StoredProcedures)
        {
            if (string.IsNullOrWhiteSpace(sp.Definition)) continue;

            var refs = ExtractTableReferences(sp.Definition, knownObjects, currentDb);
            var execRefs = ExtractCalls(sp.Definition, knownObjects);
            foreach (var (refSchema, refName, refType, refDb, via) in refs.Concat(execRefs))
            {
                if (refDb is null
                    && string.Equals(refName, sp.ProcedureName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(refSchema, sp.SchemaName, StringComparison.OrdinalIgnoreCase))
                    continue;

                result.Add(new ObjectDependency(
                    FromSchema: sp.SchemaName,
                    FromName: sp.ProcedureName,
                    FromType: "Procedure",
                    ToSchema: refSchema,
                    ToName: refName,
                    ToType: refType,
                    ToDatabase: refDb,
                    DetectedVia: via));
            }
        }

        // Parse function definitions
        foreach (var fn in schema.Functions)
        {
            if (string.IsNullOrWhiteSpace(fn.Definition)) continue;

            var refs = ExtractTableReferences(fn.Definition, knownObjects, currentDb);
            var execRefs = ExtractCalls(fn.Definition, knownObjects);
            foreach (var (refSchema, refName, refType, refDb, via) in refs.Concat(execRefs))
            {
                if (refDb is null
                    && string.Equals(refName, fn.FunctionName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(refSchema, fn.SchemaName, StringComparison.OrdinalIgnoreCase))
                    continue;

                result.Add(new ObjectDependency(
                    FromSchema: fn.SchemaName,
                    FromName: fn.FunctionName,
                    FromType: "Function",
                    ToSchema: refSchema,
                    ToName: refName,
                    ToType: refType,
                    ToDatabase: refDb,
                    DetectedVia: via));
            }
        }

        // Parse trigger definitions
        foreach (var tr in schema.Triggers)
        {
            // Trigger always depends on its parent table
            result.Add(new ObjectDependency(
                FromSchema: tr.SchemaName,
                FromName: tr.TriggerName,
                FromType: "Trigger",
                ToSchema: tr.SchemaName,
                ToName: tr.ParentTable,
                ToType: "Table",
                DetectedVia: "Trigger parent"));

            // Also parse body for additional references
            if (!string.IsNullOrWhiteSpace(tr.Definition))
            {
                var refs = ExtractTableReferences(tr.Definition, knownObjects, currentDb);
                var execRefs = ExtractCalls(tr.Definition, knownObjects);
                foreach (var (refSchema, refName, refType, refDb, via) in refs.Concat(execRefs))
                {
                    // Skip self-reference and parent table reference
                    if (refDb is null
                        && string.Equals(refName, tr.TriggerName, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(refSchema, tr.SchemaName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    result.Add(new ObjectDependency(
                        FromSchema: tr.SchemaName,
                        FromName: tr.TriggerName,
                        FromType: "Trigger",
                        ToSchema: refSchema,
                        ToName: refName,
                        ToType: refType,
                        ToDatabase: refDb,
                        DetectedVia: via));
                }
            }
        }

        // Parse job step commands
        foreach (var job in schema.Jobs)
        {
            foreach (var step in job.Steps)
            {
                if (string.IsNullOrWhiteSpace(step.Command)) continue;

                var refs = ExtractTableReferences(step.Command, knownObjects, currentDb);
                var execRefs = step.SubsystemType is "STORED_PROCEDURE" or "PLSQL_BLOCK"
                    ? ExtractPlSqlCalls(step.Command, knownObjects)
                    : ExtractExecReferences(step.Command, knownObjects);
                foreach (var (refSchema, refName, refType, refDb, via) in refs.Concat(execRefs))
                {
                    result.Add(new ObjectDependency(
                        FromSchema: "job",
                        FromName: job.JobName,
                        FromType: "Job",
                        ToSchema: refSchema,
                        ToName: refName,
                        ToType: refType,
                        ToDatabase: refDb,
                        DetectedVia: via));
                }
            }
        }

        return result;
    }

    private HashSet<(string Schema, string Name, string Type, string? Database, string Via)> ExtractExecReferences(
        string command,
        Dictionary<string, (string Schema, string Name, string Type)> knownObjects)
    {
        var found = new HashSet<(string Schema, string Name, string Type, string? Database, string Via)>();

        // Scan direct SQL and inside string literals (dynamic SQL)
        var stringLiterals = ExtractStringLiterals(command);
        var sources = new List<(string Text, string Via)> { (command, "SQL: EXEC") };
        sources.AddRange(stringLiterals.Select(s => (s, "SQL: EXEC (dynamic)")));

        foreach (var (text, via) in sources)
        {
            foreach (Match match in ExecRegex().Matches(text))
            {
                var reference = match.Groups[1].Value.Trim();
                var clean = reference.Replace("[", "").Replace("]", "").Trim();

                if (knownObjects.TryGetValue(clean, out var obj))
                {
                    found.Add((obj.Schema, obj.Name, obj.Type, null, via));
                    continue;
                }
                if (knownObjects.TryGetValue(reference, out obj))
                {
                    found.Add((obj.Schema, obj.Name, obj.Type, null, via));
                }
            }
        }

        return found;
    }

    private static HashSet<(string Schema, string Name, string Type, string? Database, string Via)> ExtractPostgreSqlReferences(
        string definition,
        Dictionary<string, (string Schema, string Name, string Type)> knownObjects)
    {
        var found = new HashSet<(string Schema, string Name, string Type, string? Database, string Via)>();

        foreach (Match match in PostgreSqlChangeRegex().Matches(definition))
            if (knownObjects.TryGetValue(match.Groups[1].Value.Replace("\"", ""), out var obj) && obj.Type is "Table" or "View")
                found.Add((obj.Schema, obj.Name, obj.Type, null, "SQL: INSERT/UPDATE/DELETE"));

        foreach (Match match in PostgreSqlCallRegex().Matches(definition))
            if (knownObjects.TryGetValue(match.Groups[1].Value.Replace("\"", ""), out var obj) && obj.Type is "Procedure" or "Function")
                found.Add((obj.Schema, obj.Name, obj.Type, null, "SQL: call"));

        return found;
    }

    [GeneratedRegex("""\b(?:INSERT\s+INTO|UPDATE(?:\s+ONLY)?|DELETE\s+FROM(?:\s+ONLY)?|MERGE\s+INTO|TRUNCATE(?:\s+TABLE)?)\s+((?:(?:"[^"]+"|\w+)\.)?(?:"[^"]+"|\w+))""", RegexOptions.IgnoreCase)]
    private static partial Regex PostgreSqlChangeRegex();

    [GeneratedRegex("""(?<![\w".])((?:(?:"[^"]+"|\w+)\.)?(?:"[^"]+"|\w+))\s*\(""")]
    private static partial Regex PostgreSqlCallRegex();

    /// <summary>PL/SQL calls a procedure just by its name, which may be part of a package or qualified by a schema.</summary>
    private static HashSet<(string Schema, string Name, string Type, string? Database, string Via)> ExtractPlSqlCalls(
        string command,
        Dictionary<string, (string Schema, string Name, string Type)> knownObjects)
    {
        var found = new HashSet<(string Schema, string Name, string Type, string? Database, string Via)>();

        foreach (Match match in PlSqlNameRegex().Matches(command))
        {
            var parts = match.Value.Replace("\"", "").Split('.');
            // Longest first: SCHEMA.PACKAGE.MEMBER, then PACKAGE.MEMBER, then PACKAGE
            for (var length = parts.Length; length > 0; length--)
            {
                if (!knownObjects.TryGetValue(string.Join('.', parts.Take(length)), out var obj)) continue;
                if (obj.Type is "Procedure" or "Function")
                    found.Add((obj.Schema, obj.Name, obj.Type, null, "SQL: PL/SQL call"));
                break;
            }
        }

        return found;
    }

    [GeneratedRegex("""(?<![\w$#".])("[^"]+"|[A-Za-z][\w$#]*)(\.("[^"]+"|[A-Za-z][\w$#]*))*""")]
    private static partial Regex PlSqlNameRegex();

    private static List<string> ExtractStringLiterals(string sql)
    {
        var literals = new List<string>();
        var matches = StringLiteralRegex().Matches(sql);
        foreach (Match match in matches)
        {
            var content = match.Groups[1].Value.Replace("''", "'");
            if (content.Length > 10) // skip trivial strings
                literals.Add(content);
        }
        return literals;
    }

    private HashSet<(string Schema, string Name, string Type, string? Database, string Via)> ExtractTableReferences(
        string definition,
        Dictionary<string, (string Schema, string Name, string Type)> knownObjects,
        string currentDatabase)
    {
        var found = new HashSet<(string Schema, string Name, string Type, string? Database, string Via)>();

        // Scan direct SQL and inside string literals (dynamic SQL)
        var stringLiterals = ExtractStringLiterals(definition);
        var sources = new List<(string Text, string Via)> { (definition, "SQL: FROM/JOIN") };
        sources.AddRange(stringLiterals.Select(s => (s, "SQL: FROM/JOIN (dynamic)")));

        foreach (var (text, via) in sources)
        {
            foreach (Match match in FromJoinRegex().Matches(text))
            {
                var reference = match.Groups[1].Value.Trim();
                var clean = reference.Replace("[", "").Replace("]", "").Trim();
                var parts = clean.Split('.');

                // 4-part name: server.database.schema.table (linked server)
                if (parts.Length >= 4)
                {
                    found.Add((parts[^2], parts[^1], "External", parts[^3], via));
                    continue;
                }

                // 3-part name: database.schema.table
                if (parts.Length == 3)
                {
                    if (string.Equals(parts[0], currentDatabase, StringComparison.OrdinalIgnoreCase))
                    {
                        var localKey = $"{parts[1]}.{parts[2]}";
                        if (knownObjects.TryGetValue(localKey, out var localObj))
                        {
                            found.Add((localObj.Schema, localObj.Name, localObj.Type, null, via));
                            continue;
                        }
                    }
                    found.Add((parts[1], parts[2], "External", parts[0], via));
                    continue;
                }

                // 1 or 2-part name: try local lookup
                if (knownObjects.TryGetValue(reference, out var obj))
                {
                    found.Add((obj.Schema, obj.Name, obj.Type, null, via));
                    continue;
                }
                if (knownObjects.TryGetValue(clean, out obj))
                {
                    found.Add((obj.Schema, obj.Name, obj.Type, null, via));
                }
            }
        }

        return found;
    }

    private List<ObjectDependency> ResolveSynonymDependencies(DatabaseSchema schema)
    {
        var result = new List<ObjectDependency>();
        var currentDb = schema.DatabaseName;

        foreach (var syn in schema.Synonyms)
        {
            var (db, targetSchema, targetName) = syn.ParseBaseObject();

            // If it references the current DB, treat as local
            if (db is not null && string.Equals(db, currentDb, StringComparison.OrdinalIgnoreCase))
                db = null;

            result.Add(new ObjectDependency(
                FromSchema: syn.SchemaName,
                FromName: syn.SynonymName,
                FromType: "Synonym",
                ToSchema: targetSchema,
                ToName: targetName,
                ToType: db is not null ? "External" : "Table",
                ToDatabase: db,
                DetectedVia: "Synonym base object"));
        }

        return result;
    }

    // Match FROM or JOIN followed by a table reference (with optional server, database, schema, brackets)
    // Supports: table, schema.table, database.schema.table, server.database.schema.table
    [GeneratedRegex(
        @"(?:FROM|JOIN)\s+((?:\[?\w+\]?\.)?(?:\[?\w+\]?\.)?(?:\[?\w+\]?\.)?(?:\[?\w+\]?))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex FromJoinRegex();

    // Match EXEC or EXECUTE followed by a procedure reference
    [GeneratedRegex(
        @"(?:EXEC|EXECUTE)\s+((?:\[?\w+\]?\.)?(?:\[?\w+\]?\.)?(?:\[?\w+\]?))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ExecRegex();

    // Match SQL string literals: '...' (handles escaped quotes '')
    // Also matches N'...' (Unicode string prefix)
    [GeneratedRegex(
        @"N?'((?:[^']|'')*)'",
        RegexOptions.Compiled)]
    private static partial Regex StringLiteralRegex();
}
