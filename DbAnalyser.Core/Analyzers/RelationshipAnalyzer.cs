using DbAnalyser.Models.Relationships;
using DbAnalyser.Models.Schema;
using DbAnalyser.Providers;

namespace DbAnalyser.Analyzers;

public class RelationshipAnalyzer : IAnalyzer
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
        var parsedDeps = ParseDependencies(result.Schema, context.ProviderType);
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

    private readonly record struct KeyTarget(TableInfo Table, ColumnInfo Key);

    private static List<ImplicitRelationship> DetectImplicitRelationships(List<TableInfo> tables, List<ForeignKeyInfo> explicitFks)
    {
        // A foreign key on one column needs a key of one column
        var targets = tables
            .Select(t => (Table: t, Keys: t.Columns.Where(c => c.IsPrimaryKey).ToList()))
            .Where(t => t.Keys.Count == 1)
            .Select(t => new KeyTarget(t.Table, t.Keys[0]))
            .ToLookup(t => t.Table.TableName, StringComparer.OrdinalIgnoreCase);

        var columnsWithFk = explicitFks
            .Select(fk => $"{fk.FromSchema}.{fk.FromTable}.{fk.FromColumn}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var result = new List<ImplicitRelationship>();
        foreach (var table in tables)
        {
            var hasOwnKey = table.Columns.Count(c => c.IsPrimaryKey) == 1;
            foreach (var column in table.Columns)
            {
                if (column.IsPrimaryKey && hasOwnKey) continue;
                if (columnsWithFk.Contains($"{table.SchemaName}.{table.TableName}.{column.Name}")) continue;

                foreach (var (tableName, confidenceOfName, reason) in PossibleTables(column.Name))
                {
                    // Tables of the same name in several schemas: only the one next to it is a good guess
                    var candidates = targets[tableName].ToList();
                    var sameSchema = candidates.Where(t => string.Equals(t.Table.SchemaName, table.SchemaName, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (sameSchema.Count > 0) candidates = sameSchema;
                    if (candidates is not [var target]) continue;

                    if (ReferenceEquals(target.Table, table) && ReferenceEquals(target.Key, column)) continue;
                    // OrderNo is not the Id of an order, unless its key is a number as well
                    if (KeySuffixes.FirstOrDefault(s => column.Name.EndsWith(s, StringComparison.OrdinalIgnoreCase)) is { } suffix
                        && !target.Key.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;

                    var type = CheckTypeCompatibility(column, target.Key);
                    if (type == TypeCompatibility.Mismatch) continue;

                    var confidence = confidenceOfName + (column.IsNullable ? -0.05 : 0.05);
                    if (type == TypeCompatibility.Compatible) confidence -= 0.1;
                    if (table.Indexes.Any(i => i.Columns.Count > 0 && string.Equals(i.Columns[0], column.Name, StringComparison.OrdinalIgnoreCase)))
                        confidence += 0.05;

                    result.Add(new ImplicitRelationship(
                        table.SchemaName, table.TableName, column.Name,
                        target.Table.SchemaName, target.Table.TableName, target.Key.Name,
                        Math.Round(Math.Min(confidence, 0.95), 2), reason));
                    break;
                }
            }
        }

        return result;
    }

    private static readonly string[] KeySuffixes = ["Key", "Number", "No", "Code"];

    private static readonly string[] PrefixesToStrip = ["Ref", "Fk", "Source", "Target", "Parent", "Child"];

    /// <summary>The names of the tables that a column could point to, best guess first.</summary>
    private static IEnumerable<(string TableName, double Confidence, string Reason)> PossibleTables(string columnName)
    {
        if (columnName.StartsWith("FK_", StringComparison.OrdinalIgnoreCase))
            yield return (columnName[3..], 0.7, $"Column name '{columnName}' is a table name with the prefix FK_");

        foreach (var suffix in (string[])["Id", .. KeySuffixes])
        {
            if (!columnName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;

            var name = columnName[..^suffix.Length].TrimEnd('_');
            if (name.Length == 0) continue;

            var confidence = suffix == "Id" ? 0.9 : 0.7;
            yield return (name, confidence, $"Column name '{columnName}' is a table name followed by {suffix}");
            foreach (var plural in Plurals(name))
                yield return (plural, confidence - (suffix == "Id" ? 0.1 : 0), $"Column name '{columnName}' matches the singular of '{plural}'");

            foreach (var prefix in PrefixesToStrip)
            {
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var stripped = name[prefix.Length..].TrimStart('_');
                if (stripped.Length == 0) continue;
                foreach (var tableName in (string[])[stripped, .. Plurals(stripped)])
                    yield return (tableName, 0.75, $"Column name '{columnName}' matches table '{tableName}' without '{prefix}'");
            }
            yield break;
        }
    }

    private static IEnumerable<string> Plurals(string name)
    {
        yield return $"{name}s";
        yield return $"{name}es";
        if (name.EndsWith('y') || name.EndsWith('Y')) yield return $"{name[..^1]}ies";
    }

    private enum TypeCompatibility { Exact, Compatible, Mismatch }

    private static readonly string[][] TypeFamilies =
    [
        ["TINYINT", "SMALLINT", "INT", "INTEGER", "BIGINT"],
        ["CHAR", "VARCHAR", "NCHAR", "NVARCHAR", "CHARACTER", "CHARACTER VARYING", "TEXT", "VARCHAR2", "NVARCHAR2"],
        ["DECIMAL", "NUMERIC", "FLOAT", "REAL", "MONEY", "SMALLMONEY"]
    ];

    private static TypeCompatibility CheckTypeCompatibility(ColumnInfo candidate, ColumnInfo key)
    {
        if (string.Equals(candidate.DataType, key.DataType, StringComparison.OrdinalIgnoreCase))
            return TypeCompatibility.Exact;

        return TypeFamilies.Any(f => f.Contains(candidate.DataType, StringComparer.OrdinalIgnoreCase) && f.Contains(key.DataType, StringComparer.OrdinalIgnoreCase))
            ? TypeCompatibility.Compatible
            : TypeCompatibility.Mismatch;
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

    private static List<ObjectDependency> ParseDependencies(DatabaseSchema schema, string providerType)
    {
        var references = new SqlReferences(schema, providerType);
        var result = new List<ObjectDependency>();

        void AddAll(string fromSchema, string fromName, string fromType, IEnumerable<SqlReference> found) => result.AddRange(found
            .Where(r => r.Database is not null
                || !string.Equals(r.Name, fromName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(r.Schema, fromSchema, StringComparison.OrdinalIgnoreCase))
            .Select(r => new ObjectDependency(fromSchema, fromName, fromType, r.Schema, r.Name, r.Type, r.Database, r.Via)));

        foreach (var v in schema.Views)
            AddAll(v.SchemaName, v.ViewName, "View", references.Find(v.Definition, v.SchemaName));
        foreach (var p in schema.StoredProcedures)
            AddAll(p.SchemaName, p.ProcedureName, "Procedure", references.Find(p.Definition, p.SchemaName));
        foreach (var f in schema.Functions)
            AddAll(f.SchemaName, f.FunctionName, "Function", references.Find(f.Definition, f.SchemaName));
        foreach (var t in schema.Triggers)
        {
            result.Add(new ObjectDependency(t.SchemaName, t.TriggerName, "Trigger", t.SchemaName, t.ParentTable, "Table", DetectedVia: "Trigger parent"));
            AddAll(t.SchemaName, t.TriggerName, "Trigger", references.Find(t.Definition, t.SchemaName));
        }
        foreach (var job in schema.Jobs)
            foreach (var step in job.Steps)
                AddAll("job", job.JobName, "Job", references.Find(step.Command, null, step.SubsystemType is "STORED_PROCEDURE" or "PLSQL_BLOCK"));

        return result;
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
}
