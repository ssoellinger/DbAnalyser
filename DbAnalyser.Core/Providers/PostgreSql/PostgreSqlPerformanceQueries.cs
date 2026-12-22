using System.Data;
using DbAnalyser.Models.Indexing;

namespace DbAnalyser.Providers.PostgreSql;

public class PostgreSqlPerformanceQueries : IPerformanceQueries
{
    public async Task<List<IndexInventoryItem>> GetIndexInventoryAsync(IDbProvider provider, CancellationToken ct)
    {
        const string sql = """
            SELECT
                n.nspname AS schema_name,
                t.relname AS table_name,
                i.relname AS index_name,
                am.amname AS index_type,
                ix.indisunique AS is_unique,
                CASE WHEN ix.indisclustered THEN true ELSE false END AS is_clustered,
                string_agg(a.attname, ', ' ORDER BY array_position(ix.indkey, a.attnum)) AS columns,
                COALESCE(s.idx_scan, 0) AS idx_scan,
                pg_relation_size(i.oid) / 1024 AS size_kb
            FROM pg_index ix
            JOIN pg_class i ON ix.indexrelid = i.oid
            JOIN pg_class t ON ix.indrelid = t.oid
            JOIN pg_namespace n ON t.relnamespace = n.oid
            JOIN pg_am am ON i.relam = am.oid
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = ANY(ix.indkey)
            LEFT JOIN pg_stat_user_indexes s ON s.indexrelid = i.oid
            -- names starting with pg_ are reserved, such as pg_toast, where long values are stored
            WHERE n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
              AND i.relname IS NOT NULL
            GROUP BY n.nspname, t.relname, i.relname, am.amname, ix.indisunique,
                     ix.indisclustered, s.idx_scan, i.oid
            ORDER BY n.nspname, t.relname, i.relname
            """;

        var dt = await provider.ExecuteQueryAsync(sql, ct);
        return dt.Rows.Cast<DataRow>().Select(row => new IndexInventoryItem(
            SchemaName: row["schema_name"]?.ToString() ?? "public",
            TableName: row["table_name"]?.ToString() ?? "",
            IndexName: row["index_name"]?.ToString() ?? "",
            IndexType: row["index_type"]?.ToString() ?? "",
            IsUnique: Convert.ToBoolean(row["is_unique"]),
            IsClustered: Convert.ToBoolean(row["is_clustered"]),
            Columns: row["columns"]?.ToString() ?? "",
            // PostgreSQL only counts how often an index was used in total
            UserSeeks: null,
            UserScans: Convert.ToInt64(row["idx_scan"]),
            UserLookups: null,
            UserUpdates: null,
            SizeKB: Convert.ToInt64(row["size_kb"])
        )).ToList();
    }

    /// <summary>
    /// Finds foreign keys without an index, which PostgreSQL does not create by itself.
    /// It keeps no record of indexes that queries could have used, so nothing else is suggested.
    /// </summary>
    public async Task<List<MissingIndexRow>> GetMissingIndexesAsync(IDbProvider provider, CancellationToken ct)
    {
        // An index serves a key if the columns of the key come first, in any order. indkey starts at 0.
        const string sql = """
            SELECT
                n.nspname AS schema_name,
                t.relname AS table_name,
                c.conname AS key_name,
                pn.nspname || '.' || p.relname AS parent,
                key.columns,
                format('CREATE INDEX ON %I.%I (%s)', n.nspname, t.relname, key.quoted_columns) AS create_statement
            FROM pg_constraint c
            JOIN pg_class t ON t.oid = c.conrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_class p ON p.oid = c.confrelid
            JOIN pg_namespace pn ON pn.oid = p.relnamespace
            CROSS JOIN LATERAL (
                SELECT string_agg(a.attname, ', ' ORDER BY k.position) AS columns,
                       string_agg(quote_ident(a.attname), ', ' ORDER BY k.position) AS quoted_columns
                FROM unnest(c.conkey) WITH ORDINALITY AS k(attnum, position)
                JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum
            ) key
            WHERE c.contype = 'f'
              AND NOT t.relispartition -- the index belongs on the partitioned table
              AND NOT EXISTS (
                  SELECT 1
                  FROM pg_index i
                  JOIN pg_class ic ON ic.oid = i.indexrelid
                  JOIN pg_am am ON am.oid = ic.relam
                  WHERE i.indrelid = c.conrelid
                    AND i.indisvalid
                    AND i.indpred IS NULL -- covers all rows
                    AND am.amname IN ('btree', 'hash')
                    AND (i.indkey::int2[])[0:cardinality(c.conkey) - 1] @> c.conkey)
            ORDER BY n.nspname, t.relname, c.conname
            """;

        var data = await provider.ExecuteQueryAsync(sql, ct);
        return data.Rows.Cast<DataRow>()
            .Select(r =>
            {
                var table = $"{r["schema_name"]}.{r["table_name"]}";
                return new MissingIndexRow(
                    r["schema_name"].ToString()!, r["table_name"].ToString()!, ImpactScore: null,
                    r["columns"].ToString(), null, null, null, null,
                    Description: $"Foreign key {r["key_name"]} ({r["columns"]}) has no index. Joins to {r["parent"]} are slower, "
                        + $"and deleting rows or changing keys there has to search all of {table}.",
                    CreateStatement: r["create_statement"].ToString());
            })
            // Two foreign keys on the same columns need only one index
            .DistinctBy(m => (m.SchemaName, m.TableName, m.EqualityColumns))
            .ToList();
    }

    public async Task<List<TableUsageRow>> GetTableUsageStatsAsync(IDbProvider provider, CancellationToken ct)
    {
        const string sql = """
            SELECT
                schemaname AS schema_name,
                relname AS table_name,
                COALESCE(seq_scan, 0) + COALESCE(idx_scan, 0) AS total_reads,
                COALESCE(n_tup_ins, 0) + COALESCE(n_tup_upd, 0) + COALESCE(n_tup_del, 0) AS total_writes,
                last_seq_scan AS last_scan,
                last_idx_scan AS last_seek
            FROM pg_stat_user_tables
            ORDER BY schemaname, relname
            """;

        try
        {
            var table = await provider.ExecuteQueryAsync(sql, ct);
            return table.Rows.Cast<DataRow>().Select(r => new TableUsageRow(
                SchemaName: r["schema_name"]?.ToString() ?? "public",
                TableName: r["table_name"]?.ToString() ?? "",
                TotalReads: Convert.ToInt64(r["total_reads"]),
                TotalWrites: Convert.ToInt64(r["total_writes"]),
                LastSeek: r["last_seek"] is DBNull ? null : Convert.ToDateTime(r["last_seek"]),
                LastScan: r["last_scan"] is DBNull ? null : Convert.ToDateTime(r["last_scan"]),
                LastLookup: null
            )).ToList();
        }
        catch
        {
            return [];
        }
    }

    public Task<List<ProcUsageRow>> GetProcExecutionStatsAsync(IDbProvider provider, CancellationToken ct) =>
        Task.FromResult<List<ProcUsageRow>>([]);

    public Task<List<FuncUsageRow>> GetFunctionExecutionStatsAsync(IDbProvider provider, CancellationToken ct) =>
        Task.FromResult<List<FuncUsageRow>>([]);

    public Task<bool> IsQueryStoreEnabledAsync(IDbProvider provider, CancellationToken ct) =>
        Task.FromResult(false);

    public Task<List<QsProcRow>> GetQueryStoreProcStatsAsync(IDbProvider provider, CancellationToken ct) =>
        Task.FromResult<List<QsProcRow>>([]);

    public Task<List<QsTextRow>> GetQueryStoreTopQueriesAsync(IDbProvider provider, int topN, CancellationToken ct) =>
        Task.FromResult<List<QsTextRow>>([]);
}
