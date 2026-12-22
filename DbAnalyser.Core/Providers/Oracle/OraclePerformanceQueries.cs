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
        var data = await TryQueryAsync(provider, sql, ct);
        return data?.Rows.Cast<DataRow>().ToDictionary(
            r => (r["OWNER"].ToString()!, r["INDEX_NAME"].ToString()!),
            r => r["VALUE"] is DBNull ? 0 : Convert.ToInt64(r["VALUE"]));
    }

    /// <summary>Returns null if the user may not read the view or it does not exist in this version.</summary>
    private static async Task<DataTable?> TryQueryAsync(IDbProvider provider, string sql, CancellationToken ct)
    {
        const int tableOrViewDoesNotExist = 942;
        const int insufficientPrivileges = 1031;

        try
        {
            return await provider.ExecuteQueryAsync(sql, ct);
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

    public async Task<string?> GetUsageNoticeAsync(IDbProvider provider, CancellationToken ct) =>
        await TryQueryAsync(provider, "SELECT 1 FROM V$SQLAREA WHERE ROWNUM = 1", ct) is null
            ? "This user may not read Oracle's statement statistics, so usage is only estimated from names, row counts and dependencies. "
              + "A database administrator can allow it with GRANT SELECT ANY DICTIONARY."
            : "Based on the statements Oracle still remembers. It forgets older ones, so an object that does not appear here may still be in use.";

    public async Task<List<TableUsageRow>> GetTableUsageStatsAsync(IDbProvider provider, CancellationToken ct)
    {
        // Block counts per table (V$SEGMENT_STATISTICS) would also include Oracle's own maintenance,
        // so this looks at executed statements instead, without those of Oracle and of this application.
        var data = await TryQueryAsync(provider, $"""
            SELECT TO_OWNER, TO_NAME, TO_TYPE, SUM(EXECUTIONS) AS EXECUTIONS, MAX(LAST_ACTIVE_TIME) AS LAST_USED,
                (SELECT COUNT(*) FROM ALL_MVIEWS m WHERE m.OWNER = TO_OWNER AND m.MVIEW_NAME = TO_NAME) AS IS_MVIEW
            FROM (
                SELECT DISTINCT d.TO_OWNER, d.TO_NAME, d.TO_TYPE, s.SQL_ID, s.EXECUTIONS, s.LAST_ACTIVE_TIME
                FROM V$OBJECT_DEPENDENCY d
                JOIN V$SQLAREA s ON s.ADDRESS = d.FROM_ADDRESS AND s.HASH_VALUE = d.FROM_HASH
                WHERE d.TO_TYPE IN (2, 4) -- table, view
                  AND s.COMMAND_TYPE IN (2, 3, 6, 7, 189) -- insert, select, update, delete, merge
                  AND s.EXECUTIONS > 0
                  AND s.PARSING_SCHEMA_NAME NOT IN ({OracleCatalogQueries.SystemSchemas})
                  AND (s.MODULE IS NULL OR s.MODULE <> NVL(SYS_CONTEXT('USERENV', 'MODULE'), ' '))
                  -- sampling queries of the optimizer, which run under the user's name
                  AND s.SQL_TEXT NOT LIKE '%OPT_DYN_SAMP%' AND s.SQL_TEXT NOT LIKE '%DS_SVC%'
                  -- statements can outlive the objects they used
                  AND EXISTS (SELECT 1 FROM ALL_OBJECTS o WHERE o.OWNER = d.TO_OWNER AND o.OBJECT_NAME = d.TO_NAME)
                  {OracleCatalogQueries.SchemaFilter(provider, "d.TO_OWNER")}
            )
            GROUP BY TO_OWNER, TO_NAME, TO_TYPE
            """, ct);

        return data is null ? [] : data.Rows.Cast<DataRow>().Select(r =>
        {
            var executions = Convert.ToInt64(r["EXECUTIONS"]);
            var lastUsed = r["LAST_USED"] is DBNull ? null : (DateTime?)Convert.ToDateTime(r["LAST_USED"]);
            return new TableUsageRow(r["TO_OWNER"].ToString()!, r["TO_NAME"].ToString()!, executions, 0, null, lastUsed, null)
            {
                ObjectType = Convert.ToInt32(r["TO_TYPE"]) == 4 || Convert.ToInt32(r["IS_MVIEW"]) > 0 ? "View" : "Table",
                Evidence = $"Used by statements that ran {executions:N0} times, last at {lastUsed:yyyy-MM-dd HH:mm}"
            };
        }).ToList();
    }

    public async Task<List<ProcUsageRow>> GetProcExecutionStatsAsync(IDbProvider provider, CancellationToken ct) =>
        (await GetExecutionsAsync(provider, "'PROCEDURE', 'PACKAGE', 'PACKAGE BODY'", ct))
            .Select(e => new ProcUsageRow(e.Schema, e.Name, e.Executions, null)).ToList();

    public async Task<List<FuncUsageRow>> GetFunctionExecutionStatsAsync(IDbProvider provider, CancellationToken ct) =>
        (await GetExecutionsAsync(provider, "'FUNCTION'", ct))
            .Select(e => new FuncUsageRow(e.Schema, e.Name, e.Executions, null)).ToList();

    // Only objects that ran: zero just means that Oracle does not remember a run
    private static async Task<List<(string Schema, string Name, long Executions)>> GetExecutionsAsync(
        IDbProvider provider, string types, CancellationToken ct)
    {
        var data = await TryQueryAsync(provider, $"""
            SELECT c.OWNER, c.NAME, MAX(c.EXECUTIONS) AS EXECUTIONS
            FROM V$DB_OBJECT_CACHE c
            WHERE c.TYPE IN ({types}) AND c.EXECUTIONS > 0
              AND EXISTS (SELECT 1 FROM ALL_OBJECTS o WHERE o.OWNER = c.OWNER AND o.OBJECT_NAME = c.NAME)
            {OracleCatalogQueries.SchemaFilter(provider, "c.OWNER")}
            GROUP BY c.OWNER, c.NAME
            """, ct);

        return data is null ? [] : data.Rows.Cast<DataRow>().Select(r =>
            (r["OWNER"].ToString()!, r["NAME"].ToString()!, Convert.ToInt64(r["EXECUTIONS"]))).ToList();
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
