using System.Data;
using DbAnalyser.Models.Profiling;
using DbAnalyser.Providers;

namespace DbAnalyser.Analyzers;

public class DataProfileAnalyzer : IAnalyzer
{
    public string Name => "profiling";

    /// <summary>Every column is read completely, which slows the database down for others.</summary>
    public const long MaximumRows = 5_000_000;

    public async Task AnalyzeAsync(AnalysisContext context, AnalysisResult result, CancellationToken ct = default)
    {
        if (result.Schema is null)
            throw new InvalidOperationException("Schema analysis must run before profiling.");

        var rowCounts = (await context.CatalogQueries.GetRowCountsAsync(context.Provider, ct))
            .DistinctBy(r => (r.SchemaName, r.TableName))
            .ToDictionary(r => (r.SchemaName, r.TableName), r => r.RowCount);
        var profiles = new List<TableProfile>();

        foreach (var table in result.Schema.Tables)
        {
            // A single table was chosen on purpose
            if (result.Schema.Tables.Count > 1 && rowCounts.TryGetValue((table.SchemaName, table.TableName), out var rowCount) && rowCount > MaximumRows)
            {
                profiles.Add(new TableProfile { SchemaName = table.SchemaName, TableName = table.TableName, RowCount = rowCount, IsTooLarge = true });
                continue;
            }

            var profile = await ProfileTableAsync(context, table.SchemaName, table.TableName, table.Columns, ct);
            profiles.Add(profile);
        }

        result.Profiles = profiles;
    }

    private async Task<TableProfile> ProfileTableAsync(
        AnalysisContext context,
        string schema,
        string table,
        List<Models.Schema.ColumnInfo> columns,
        CancellationToken ct)
    {
        var profile = new TableProfile
        {
            SchemaName = schema,
            TableName = table
        };

        var countSql = context.CatalogQueries.BuildCountSql(schema, table);
        var countResult = await context.Provider.ExecuteScalarAsync(countSql, ct);
        profile.RowCount = Convert.ToInt64(countResult ?? 0);

        if (profile.RowCount == 0)
        {
            profile.ColumnProfiles = columns.Select(c => new ColumnProfile
            {
                ColumnName = c.Name,
                DataType = c.DataType,
                TotalCount = 0,
                NullCount = 0,
                DistinctCount = 0
            }).ToList();
            return profile;
        }

        foreach (var col in columns)
        {
            var colProfile = await ProfileColumnAsync(context, schema, table, col, profile.RowCount, ct);
            profile.ColumnProfiles.Add(colProfile);
        }

        return profile;
    }

    private async Task<ColumnProfile> ProfileColumnAsync(
        AnalysisContext context,
        string schema,
        string table,
        Models.Schema.ColumnInfo column,
        long rowCount,
        CancellationToken ct)
    {
        var colProfile = new ColumnProfile
        {
            ColumnName = column.Name,
            DataType = column.DataType,
            TotalCount = rowCount
        };

        var level = context.CatalogQueries.GetProfileLevel(column.DataType);
        if (level == ColumnProfileLevel.NullCount)
        {
            if (column.IsNullable)
            {
                var nullSql = context.CatalogQueries.BuildNullCountSql(schema, table, column.Name);
                colProfile.NullCount = Convert.ToInt64(
                    await context.Provider.ExecuteScalarAsync(nullSql, ct) ?? 0);
            }
            else
            {
                colProfile.NullCount = 0;
            }
            return colProfile;
        }

        var sql = context.CatalogQueries.BuildColumnProfileSql(
            schema, table, column.Name, level == ColumnProfileLevel.MinMax, column.DataType);

        var data = await context.Provider.ExecuteQueryAsync(sql, ct);
        if (data.Rows.Count > 0)
        {
            var row = data.Rows[0];
            colProfile.NullCount = Convert.ToInt64(row["NullCount"]);
            colProfile.DistinctCount = Convert.ToInt64(row["DistinctCount"]);
            colProfile.MinValue = row["MinVal"] as string;
            colProfile.MaxValue = row["MaxVal"] as string;
        }

        return colProfile;
    }
}
