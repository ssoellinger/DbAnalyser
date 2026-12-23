using System.Text.RegularExpressions;
using DbAnalyser.Models.Quality;
using DbAnalyser.Models.Relationships;
using DbAnalyser.Models.Schema;
using DbAnalyser.Providers;

namespace DbAnalyser.Analyzers;

public partial class QualityAnalyzer : IAnalyzer
{
    public string Name => "quality";

    public Task AnalyzeAsync(AnalysisContext context, AnalysisResult result, CancellationToken ct = default)
    {
        if (result.Schema is null)
            throw new InvalidOperationException("Schema analysis must run before quality analysis.");

        var issues = new List<QualityIssue>();

        foreach (var table in result.Schema.Tables)
        {
            CheckMissingPrimaryKey(table, issues);
            CheckMissingIndexes(table, issues);
            CheckNamingConventions(table, context.ProviderType, issues);
            CheckWidenColumns(table, issues);
        }

        CheckOrphanedTables(result.Schema.Tables, issues);
        CheckMissingForeignKeys(result.Schema.Tables, result.Relationships, context.ProviderType, issues);

        result.QualityIssues = issues;
        return Task.CompletedTask;
    }

    private void CheckMissingPrimaryKey(TableInfo table, List<QualityIssue> issues)
    {
        if (!table.Columns.Any(c => c.IsPrimaryKey))
        {
            issues.Add(new QualityIssue(
                Category: "Design",
                Severity: IssueSeverity.Error,
                ObjectName: table.FullName,
                Description: "Table has no primary key.",
                Recommendation: "Add a primary key to ensure entity integrity and improve query performance."));
        }
    }

    private void CheckMissingIndexes(TableInfo table, List<QualityIssue> issues)
    {
        // The columns of a foreign key have to be the first ones of an index, in any order
        foreach (var fk in table.ForeignKeys.GroupBy(f => f.Name))
        {
            var columns = fk.Select(f => f.FromColumn).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!table.Indexes.Any(idx => CanFindRows(idx.Filter, columns) && columns.SetEquals(idx.Columns.Take(columns.Count))))
            {
                var names = string.Join(", ", fk.Select(f => f.FromColumn));
                issues.Add(new QualityIssue(
                    Category: "Performance",
                    Severity: IssueSeverity.Warning,
                    ObjectName: $"{table.FullName}.{fk.First().FromColumn}",
                    Description: $"Foreign key column '{names}' has no index.",
                    Recommendation: "Add an index on the FK column to improve JOIN and DELETE performance."));
            }
        }
    }

    /// <summary>An index that only leaves out rows without a value finds every row that a foreign key can ask for.</summary>
    private static bool CanFindRows(string? filter, HashSet<string> columns)
    {
        if (filter is null) return true;
        var conditions = WhiteSpaceRegex().Replace(FilterQuotesRegex().Replace(filter, ""), " ").Trim();
        return Regex.Split(conditions, " AND ", RegexOptions.IgnoreCase).All(condition =>
            condition.EndsWith(" IS NOT NULL", StringComparison.OrdinalIgnoreCase) && columns.Contains(condition[..^" IS NOT NULL".Length]));
    }

    [GeneratedRegex(@"[()\[\]""]")]
    private static partial Regex FilterQuotesRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpaceRegex();

    private void CheckNamingConventions(TableInfo table, string providerType, List<QualityIssue> issues)
    {
        // Check for inconsistent casing
        if (MixedCaseRegex().IsMatch(table.TableName) && table.TableName.Contains('_'))
        {
            issues.Add(new QualityIssue(
                Category: "Naming",
                Severity: IssueSeverity.Info,
                ObjectName: table.FullName,
                Description: "Table name mixes PascalCase and snake_case.",
                Recommendation: "Choose a consistent naming convention."));
        }

        foreach (var col in table.Columns)
        {
            if (ReservedWords.Contains(col.Name, providerType))
            {
                issues.Add(new QualityIssue(
                    Category: "Naming",
                    Severity: IssueSeverity.Info,
                    ObjectName: $"{table.FullName}.{col.Name}",
                    Description: $"Column name '{col.Name}' is a reserved word.",
                    Recommendation: $"Every query has to write it as {SqlName.Quote(col.Name, providerType)}. Choose another name for new columns."));
            }
        }
    }

    private void CheckWidenColumns(TableInfo table, List<QualityIssue> issues)
    {
        foreach (var col in table.Columns)
        {
            if (col.DataType.Equals("nvarchar", StringComparison.OrdinalIgnoreCase) && col.MaxLength == -1)
            {
                issues.Add(new QualityIssue(
                    Category: "Design",
                    Severity: IssueSeverity.Info,
                    ObjectName: $"{table.FullName}.{col.Name}",
                    Description: $"Column uses NVARCHAR(MAX).",
                    Recommendation: "Consider whether a bounded length would be more appropriate."));
            }
        }
    }

    private void CheckOrphanedTables(List<TableInfo> tables, List<QualityIssue> issues)
    {
        var allFkTargets = tables
            .SelectMany(t => t.ForeignKeys)
            .Select(fk => $"{fk.ToSchema}.{fk.ToTable}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var allFkSources = tables
            .Where(t => t.ForeignKeys.Count > 0)
            .Select(t => t.FullName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var table in tables)
        {
            var isReferenced = allFkTargets.Contains(table.FullName);
            var hasOutgoingFks = allFkSources.Contains(table.FullName);

            if (!isReferenced && !hasOutgoingFks && tables.Count > 1)
            {
                issues.Add(new QualityIssue(
                    Category: "Design",
                    Severity: IssueSeverity.Info,
                    ObjectName: table.FullName,
                    Description: "Table has no foreign key relationships (orphaned).",
                    Recommendation: "Verify this table is intentionally standalone."));
            }
        }
    }

    private void CheckMissingForeignKeys(List<TableInfo> tables, RelationshipMap? relationships, string providerType, List<QualityIssue> issues)
    {
        if (relationships is null) return;

        var types = tables.SelectMany(t => t.Columns.Select(c => (Key: $"{t.SchemaName}.{t.TableName}.{c.Name}", c.DataType)))
            .DistinctBy(c => c.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(c => c.Key, c => c.DataType, StringComparer.OrdinalIgnoreCase);
        string? TypeOf(string schema, string table, string column) => types.GetValueOrDefault($"{schema}.{table}.{column}");

        foreach (var rel in relationships.ImplicitRelationships)
        {
            var severity = rel.Confidence >= 0.8 ? IssueSeverity.Warning : IssueSeverity.Info;
            var constraintName = $"FK_{rel.FromTable}_{rel.ToTable}_{rel.FromColumn}";
            string Quote(string name) => SqlName.Quote(name, providerType);
            var sql = $"ALTER TABLE {Quote(rel.FromSchema)}.{Quote(rel.FromTable)} ADD CONSTRAINT {Quote(constraintName)} "
                + $"FOREIGN KEY ({Quote(rel.FromColumn)}) REFERENCES {Quote(rel.ToSchema)}.{Quote(rel.ToTable)} ({Quote(rel.ToColumn)});";

            // SQL Server refuses a foreign key between columns of different types
            var fromType = TypeOf(rel.FromSchema, rel.FromTable, rel.FromColumn);
            var toType = TypeOf(rel.ToSchema, rel.ToTable, rel.ToColumn);
            if (providerType == "sqlserver" && !string.Equals(fromType, toType, StringComparison.OrdinalIgnoreCase))
                sql = $"Not possible as it is, because the types differ ({fromType} and {toType}). Give both columns the same type first.";

            issues.Add(new QualityIssue(
                Category: "Referential Integrity",
                Severity: severity,
                ObjectName: $"{rel.FromSchema}.{rel.FromTable}.{rel.FromColumn}",
                Description: $"Potential missing foreign key to {rel.ToSchema}.{rel.ToTable}.{rel.ToColumn} (confidence: {rel.Confidence:P0}).",
                Recommendation: sql));
        }
    }

    [GeneratedRegex("[A-Z][a-z]")]
    private static partial Regex MixedCaseRegex();
}
