using System.Data;
using DbAnalyser.Models.Indexing;
using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.Providers.Oracle;

public class OraclePerformanceQueries : IPerformanceQueries
{
    public async Task<List<IndexInventoryItem>> GetIndexInventoryAsync(IDbProvider provider, CancellationToken ct)
    {
        // LOB indexes are internal and have no columns
        var indexes = await provider.ExecuteQueryAsync($"""
            SELECT i.OWNER, i.INDEX_NAME, i.TABLE_OWNER, i.TABLE_NAME, i.INDEX_TYPE, i.UNIQUENESS
            FROM ALL_INDEXES i
            WHERE i.INDEX_TYPE <> 'LOB' AND i.DROPPED = 'NO'
            {OracleCatalogQueries.SchemaFilter(provider, "i.TABLE_OWNER")}
            ORDER BY i.TABLE_OWNER, i.TABLE_NAME, i.INDEX_NAME
            """, ct);

        // Descending and function-based columns have a generated name; their expression says what is indexed.
        // It is a LONG, which cannot be aggregated in SQL.
        var columnRows = await provider.ExecuteQueryAsync($"""
            SELECT c.INDEX_OWNER, c.INDEX_NAME, c.COLUMN_NAME, c.DESCEND, e.COLUMN_EXPRESSION
            FROM ALL_IND_COLUMNS c
            LEFT JOIN ALL_IND_EXPRESSIONS e
                ON e.INDEX_OWNER = c.INDEX_OWNER AND e.INDEX_NAME = c.INDEX_NAME AND e.COLUMN_POSITION = c.COLUMN_POSITION
            WHERE 1=1
            {OracleCatalogQueries.SchemaFilter(provider, "c.TABLE_OWNER")}
            ORDER BY c.INDEX_OWNER, c.INDEX_NAME, c.COLUMN_POSITION
            """, ct);
        var columns = columnRows.Rows.Cast<DataRow>().ToLookup(
            r => (r["INDEX_OWNER"].ToString()!, r["INDEX_NAME"].ToString()!), ColumnText);

        // Other schemas need dictionary access; the user's own segments are always visible
        var sizes = await TryReadByIndexAsync(provider, """
            SELECT OWNER, SEGMENT_NAME AS INDEX_NAME, SUM(BYTES) / 1024 AS VALUE
            FROM DBA_SEGMENTS WHERE SEGMENT_TYPE LIKE 'INDEX%' GROUP BY OWNER, SEGMENT_NAME
            """, ct)
            ?? await TryReadByIndexAsync(provider, """
            SELECT USER AS OWNER, SEGMENT_NAME AS INDEX_NAME, SUM(BYTES) / 1024 AS VALUE
            FROM USER_SEGMENTS WHERE SEGMENT_TYPE LIKE 'INDEX%' GROUP BY SEGMENT_NAME
            """, ct)
            ?? [];

        // Available from 12.2. Oracle samples these counts and does not split them into seeks and scans.
        var accesses = await TryReadByIndexAsync(provider, """
            SELECT OWNER, NAME AS INDEX_NAME, SUM(TOTAL_ACCESS_COUNT) AS VALUE
            FROM DBA_INDEX_USAGE GROUP BY OWNER, NAME
            """, ct)
            ?? [];

        return indexes.Rows.Cast<DataRow>().Select(r =>
        {
            var key = (r["OWNER"].ToString()!, r["INDEX_NAME"].ToString()!);
            var type = r["INDEX_TYPE"].ToString()!;
            return new IndexInventoryItem(
                SchemaName: r["TABLE_OWNER"].ToString()!,
                TableName: r["TABLE_NAME"].ToString()!,
                IndexName: key.Item2,
                IndexType: type,
                IsUnique: r["UNIQUENESS"].ToString() == "UNIQUE",
                IsClustered: type == "IOT - TOP", // index-organized table: the index holds the rows
                Columns: string.Join(", ", columns[key]),
                UserSeeks: 0,
                UserScans: accesses.GetValueOrDefault(key),
                UserLookups: 0,
                UserUpdates: 0,
                SizeKB: sizes.GetValueOrDefault(key));
        }).ToList();
    }

    private static string ColumnText(DataRow row)
    {
        var descending = row["DESCEND"].ToString() == "DESC";
        if (row["COLUMN_EXPRESSION"] is not string expression)
            return row["COLUMN_NAME"].ToString()!;

        return descending ? $"{expression.Trim('"')} DESC" : expression;
    }

    /// <summary>Reads one number per index, or returns null if the user may not read the view or it does not exist.</summary>
    private static async Task<Dictionary<(string Owner, string Name), long>?> TryReadByIndexAsync(
        IDbProvider provider, string sql, CancellationToken ct)
    {
        const int tableOrViewDoesNotExist = 942;
        const int insufficientPrivileges = 1031;

        try
        {
            var data = await provider.ExecuteQueryAsync(sql, ct);
            return data.Rows.Cast<DataRow>().ToDictionary(
                r => (r["OWNER"].ToString()!, r["INDEX_NAME"].ToString()!),
                r => r["VALUE"] is DBNull ? 0 : Convert.ToInt64(r["VALUE"]));
        }
        catch (OracleException ex) when (ex.Number is tableOrViewDoesNotExist or insufficientPrivileges)
        {
            return null;
        }
    }

    public Task<List<MissingIndexRow>> GetMissingIndexesAsync(IDbProvider provider, CancellationToken ct)
    {
        // Oracle doesn't have a built-in missing index advisor like SQL Server
        return Task.FromResult(new List<MissingIndexRow>());
    }

    public Task<List<TableUsageRow>> GetTableUsageStatsAsync(IDbProvider provider, CancellationToken ct)
    {
        // Requires Oracle Diagnostic Pack license
        return Task.FromResult(new List<TableUsageRow>());
    }

    public Task<List<ProcUsageRow>> GetProcExecutionStatsAsync(IDbProvider provider, CancellationToken ct)
    {
        return Task.FromResult(new List<ProcUsageRow>());
    }

    public Task<List<FuncUsageRow>> GetFunctionExecutionStatsAsync(IDbProvider provider, CancellationToken ct)
    {
        return Task.FromResult(new List<FuncUsageRow>());
    }

    public Task<bool> IsQueryStoreEnabledAsync(IDbProvider provider, CancellationToken ct)
    {
        // Oracle doesn't have Query Store
        return Task.FromResult(false);
    }

    public Task<List<QsProcRow>> GetQueryStoreProcStatsAsync(IDbProvider provider, CancellationToken ct)
    {
        return Task.FromResult(new List<QsProcRow>());
    }

    public Task<List<QsTextRow>> GetQueryStoreTopQueriesAsync(IDbProvider provider, int topN, CancellationToken ct)
    {
        return Task.FromResult(new List<QsTextRow>());
    }
}
