using System.Data;
using System.Security.Cryptography;
using System.Text;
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
            """, ct);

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
                UserSeeks: null,
                UserScans: accesses?.GetValueOrDefault(key),
                UserLookups: null,
                UserUpdates: null,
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

    /// <summary>
    /// Finds foreign keys without an index. Oracle's own advisor needs a paid licence, so nothing else is suggested.
    /// </summary>
    public async Task<List<MissingIndexRow>> GetMissingIndexesAsync(IDbProvider provider, CancellationToken ct)
    {
        var keyRows = await provider.ExecuteQueryAsync($"""
            SELECT c.OWNER, c.TABLE_NAME, c.CONSTRAINT_NAME, cc.COLUMN_NAME, p.OWNER || '.' || p.TABLE_NAME AS PARENT
            FROM ALL_CONSTRAINTS c
            JOIN ALL_CONS_COLUMNS cc ON cc.OWNER = c.OWNER AND cc.CONSTRAINT_NAME = c.CONSTRAINT_NAME
            LEFT JOIN ALL_CONSTRAINTS p ON p.OWNER = c.R_OWNER AND p.CONSTRAINT_NAME = c.R_CONSTRAINT_NAME
            WHERE c.CONSTRAINT_TYPE = 'R'
            {OracleCatalogQueries.SchemaFilter(provider, "c.OWNER")}
            ORDER BY c.OWNER, c.TABLE_NAME, c.CONSTRAINT_NAME, cc.POSITION
            """, ct);
        var indexRows = await provider.ExecuteQueryAsync($"""
            SELECT TABLE_OWNER, TABLE_NAME, INDEX_OWNER, INDEX_NAME, COLUMN_NAME
            FROM ALL_IND_COLUMNS
            WHERE 1=1
            {OracleCatalogQueries.SchemaFilter(provider, "TABLE_OWNER")}
            ORDER BY INDEX_OWNER, INDEX_NAME, COLUMN_POSITION
            """, ct);

        static string Text(DataRow row, string column) => row[column].ToString()!;
        var indexes = indexRows.Rows.Cast<DataRow>()
            .GroupBy(r => (Owner: Text(r, "INDEX_OWNER"), Name: Text(r, "INDEX_NAME")))
            .ToLookup(
                g => (Text(g.First(), "TABLE_OWNER"), Text(g.First(), "TABLE_NAME")),
                g => g.Select(r => Text(r, "COLUMN_NAME")).ToList());

        var missing = new List<MissingIndexRow>();
        foreach (var key in keyRows.Rows.Cast<DataRow>()
            .GroupBy(r => (Owner: Text(r, "OWNER"), Table: Text(r, "TABLE_NAME"), Name: Text(r, "CONSTRAINT_NAME"))))
        {
            var (owner, table, name) = key.Key;
            var columns = key.Select(r => Text(r, "COLUMN_NAME")).ToList();

            // The columns of the key must come first in the index, in any order
            if (indexes[(owner, table)].Any(index => columns.ToHashSet().SetEquals(index.Take(columns.Count))))
                continue;

            var columnList = string.Join(", ", columns);
            // Two foreign keys on the same columns need only one index
            if (missing.Any(m => m.SchemaName == owner && m.TableName == table && m.EqualityColumns == columnList))
                continue;

            var parent = Text(key.First(), "PARENT");
            missing.Add(new MissingIndexRow(owner, table, ImpactScore: null, columnList, null, null, null, null,
                Description: $"Foreign key {name} ({columnList}) has no index. "
                    + $"Joins to {(parent == "." ? "the referenced table" : parent)} are slower, "
                    + $"and deleting or changing keys there can lock {owner}.{table}.",
                CreateStatement: $"CREATE INDEX \"{owner}\".\"{IndexNameFor(table, columns)}\" ON \"{owner}\".\"{table}\" "
                    + $"({string.Join(", ", columns.Select(c => $"\"{c}\""))})"));
        }
        return missing;
    }

    /// <summary>A readable name within the 30 characters that Oracle 12.1 allows.</summary>
    private static string IndexNameFor(string table, List<string> columns)
    {
        const int maxLength = 30;
        var name = $"IX_{table}_{string.Join("_", columns)}".Replace(' ', '_');
        if (name.Length <= maxLength) return name;

        // Shortened names could be equal, so part of a hash of the full one keeps them apart
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..6];
        return $"{name[..(maxLength - 7)]}_{hash}";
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
