using System.Data;

namespace DbAnalyser.Providers.PostgreSql;

public class PostgreSqlCatalogQueries : ICatalogQueries
{
    public async Task<List<ColumnRow>> GetAllColumnsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                c.table_schema,
                c.table_name,
                t.table_type,
                c.column_name,
                -- arrays and user-defined types are only named in the system catalog
                CASE WHEN c.data_type IN ('ARRAY', 'USER-DEFINED') THEN (
                    SELECT format_type(a.atttypid, a.atttypmod) FROM pg_attribute a
                    WHERE a.attrelid = ( -- a cast to regclass would fail if the table is dropped meanwhile
                            SELECT t.oid FROM pg_class t JOIN pg_namespace n ON n.oid = t.relnamespace
                            WHERE n.nspname = c.table_schema AND t.relname = c.table_name)
                        AND a.attname = c.column_name
                ) ELSE c.data_type::text END AS data_type,
                c.character_maximum_length,
                c.numeric_precision,
                c.numeric_scale,
                c.is_nullable,
                CASE WHEN c.is_generated = 'ALWAYS' THEN c.generation_expression ELSE c.column_default END AS column_default,
                c.ordinal_position,
                CASE WHEN pk.column_name IS NOT NULL THEN 1 ELSE 0 END AS is_primary_key,
                CASE WHEN c.column_default LIKE 'nextval(%' THEN 1
                     WHEN c.is_identity = 'YES' THEN 1
                     ELSE 0 END AS is_identity,
                CASE WHEN c.is_generated = 'ALWAYS' THEN 1 ELSE 0 END AS is_computed
            FROM information_schema.columns c
            JOIN information_schema.tables t
                ON c.table_schema = t.table_schema AND c.table_name = t.table_name
            LEFT JOIN (
                -- information_schema hides the keys from users who may only read
                SELECT n.nspname AS table_schema, t.relname AS table_name, a.attname AS column_name
                FROM pg_constraint k
                JOIN pg_class t ON t.oid = k.conrelid
                JOIN pg_namespace n ON n.oid = t.relnamespace
                JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = ANY (k.conkey)
                WHERE k.contype = 'p'
            ) pk ON c.table_schema = pk.table_schema
                AND c.table_name = pk.table_name
                AND c.column_name = pk.column_name
            WHERE c.table_schema NOT IN ('pg_catalog', 'information_schema')
            ORDER BY c.table_schema, c.table_name, c.ordinal_position
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ColumnRow(
            Schema: r["table_schema"].ToString()!,
            Table: r["table_name"].ToString()!,
            TableType: r["table_type"].ToString()! == "BASE TABLE" ? "BASE TABLE" : "VIEW",
            Name: r["column_name"].ToString()!,
            DataType: r["data_type"].ToString()!,
            MaxLength: r["character_maximum_length"] is DBNull ? null : Convert.ToInt32(r["character_maximum_length"]),
            Precision: r["numeric_precision"] is DBNull ? null : Convert.ToInt32(r["numeric_precision"]),
            Scale: r["numeric_scale"] is DBNull ? null : Convert.ToInt32(r["numeric_scale"]),
            IsNullable: r["is_nullable"].ToString() == "YES",
            IsPrimaryKey: Convert.ToInt32(r["is_primary_key"]) == 1,
            IsIdentity: Convert.ToInt32(r["is_identity"]) == 1,
            IsComputed: Convert.ToInt32(r["is_computed"]) == 1,
            DefaultValue: r["column_default"] as string,
            OrdinalPosition: Convert.ToInt32(r["ordinal_position"])
        )).ToList();
    }

    /// <summary>
    /// Columns of the index "ix" on table "t". An expression has column number 0 and is shown as its text,
    /// without spaces after commas, because ", " separates the columns.
    /// </summary>
    internal const string IndexColumns = """
        (SELECT string_agg(COALESCE(a.attname::text, replace(pg_get_indexdef(ix.indexrelid, k.position::int, true), ', ', ',')),
                           ', ' ORDER BY k.position)
         FROM unnest(ix.indkey::int2[]) WITH ORDINALITY AS k(attnum, position)
         LEFT JOIN pg_attribute a ON a.attrelid = ix.indrelid AND a.attnum = k.attnum
         WHERE k.position <= COALESCE((to_jsonb(ix)->>'indnkeyatts')::int, ix.indnatts))
        """;

    // Read through JSON, because the column with the number of key columns only exists since version 11
    private const string IncludedColumns = """
        (SELECT string_agg(a.attname::text, ', ' ORDER BY k.position)
         FROM unnest(ix.indkey::int2[]) WITH ORDINALITY AS k(attnum, position)
         JOIN pg_attribute a ON a.attrelid = ix.indrelid AND a.attnum = k.attnum
         WHERE k.position > (to_jsonb(ix)->>'indnkeyatts')::int)
        """;

    public async Task<List<IndexRow>> GetAllIndexesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT
                n.nspname AS schema_name,
                t.relname AS table_name,
                i.relname AS index_name,
                am.amname AS index_type,
                ix.indisunique AS is_unique,
                CASE WHEN ix.indisclustered THEN true ELSE false END AS is_clustered,
                {IndexColumns} AS columns,
                {IncludedColumns} AS included_columns,
                pg_get_expr(ix.indpred, ix.indrelid) AS filter
            FROM pg_index ix
            JOIN pg_class i ON ix.indexrelid = i.oid
            JOIN pg_class t ON ix.indrelid = t.oid
            JOIN pg_namespace n ON t.relnamespace = n.oid
            JOIN pg_am am ON i.relam = am.oid
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND i.relname IS NOT NULL
            ORDER BY n.nspname, t.relname, i.relname
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new IndexRow(
            SchemaName: r["schema_name"].ToString()!,
            TableName: r["table_name"].ToString()!,
            IndexName: r["index_name"].ToString()!,
            IndexType: r["index_type"].ToString()!,
            IsUnique: Convert.ToBoolean(r["is_unique"]),
            IsClustered: Convert.ToBoolean(r["is_clustered"]),
            Columns: r["columns"].ToString()!,
            IncludedColumns: r["included_columns"] as string,
            Filter: r["filter"] as string
        )).ToList();
    }

    public async Task<List<ForeignKeyRow>> GetAllForeignKeysAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                k.conname AS fk_name,
                from_n.nspname AS from_schema,
                from_t.relname AS from_table,
                from_a.attname AS from_column,
                to_n.nspname AS to_schema,
                to_t.relname AS to_table,
                to_a.attname AS to_column,
                CASE k.confdeltype WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT'
                    WHEN 'r' THEN 'RESTRICT' ELSE 'NO ACTION' END AS delete_rule,
                CASE k.confupdtype WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT'
                    WHEN 'r' THEN 'RESTRICT' ELSE 'NO ACTION' END AS update_rule
            FROM pg_constraint k
            JOIN pg_class from_t ON from_t.oid = k.conrelid
            JOIN pg_namespace from_n ON from_n.oid = from_t.relnamespace
            JOIN pg_class to_t ON to_t.oid = k.confrelid
            JOIN pg_namespace to_n ON to_n.oid = to_t.relnamespace
            CROSS JOIN LATERAL unnest(k.conkey, k.confkey) WITH ORDINALITY AS pair(from_number, to_number, position)
            JOIN pg_attribute from_a ON from_a.attrelid = k.conrelid AND from_a.attnum = pair.from_number
            JOIN pg_attribute to_a ON to_a.attrelid = k.confrelid AND to_a.attnum = pair.to_number
            -- a foreign key to a table with partitions is there again for each of them
            WHERE k.contype = 'f' AND NOT EXISTS (
                SELECT 1 FROM pg_constraint whole WHERE whole.oid = k.conparentid AND whole.conrelid = k.conrelid)
              AND from_n.nspname NOT IN ('pg_catalog', 'information_schema')
            ORDER BY from_schema, from_table, fk_name, pair.position
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ForeignKeyRow(
            FkName: r["fk_name"].ToString()!,
            FromSchema: r["from_schema"].ToString()!,
            FromTable: r["from_table"].ToString()!,
            FromColumn: r["from_column"].ToString()!,
            ToSchema: r["to_schema"].ToString()!,
            ToTable: r["to_table"].ToString()!,
            ToColumn: r["to_column"].ToString()!,
            DeleteRule: r["delete_rule"].ToString()!,
            UpdateRule: r["update_rule"].ToString()!
        )).ToList();
    }

    public async Task<List<ViewRow>> GetAllViewsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                v.table_schema,
                v.table_name,
                COALESCE(pg_get_viewdef(c.oid, true), '') AS definition
            FROM information_schema.views v
            JOIN pg_class c ON c.relname = v.table_name
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = v.table_schema
            WHERE v.table_schema NOT IN ('pg_catalog', 'information_schema')
            ORDER BY v.table_schema, v.table_name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ViewRow(
            r["table_schema"].ToString()!,
            r["table_name"].ToString()!,
            r["definition"].ToString()!
        )).ToList();
    }

    public async Task<List<StoredProcRow>> GetStoredProceduresAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                n.nspname AS schema_name,
                p.proname AS procedure_name,
                COALESCE(pg_get_functiondef(p.oid), '') AS definition,
                NULL AS last_modified
            FROM pg_proc p
            JOIN pg_namespace n ON p.pronamespace = n.oid
            WHERE p.prokind = 'p'
              AND n.nspname NOT IN ('pg_catalog', 'information_schema')
            ORDER BY n.nspname, p.proname
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new StoredProcRow(
            SchemaName: r["schema_name"].ToString()!,
            ProcedureName: r["procedure_name"].ToString()!,
            Definition: r["definition"].ToString()!,
            LastModified: r["last_modified"] is DBNull ? null : Convert.ToDateTime(r["last_modified"])
        )).ToList();
    }

    public async Task<List<FunctionRow>> GetFunctionsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                n.nspname AS schema_name,
                p.proname AS function_name,
                CASE p.proretset
                    WHEN true THEN 'Set-Returning'
                    ELSE 'Scalar'
                END AS function_type,
                COALESCE(pg_get_functiondef(p.oid), '') AS definition,
                NULL AS last_modified
            FROM pg_proc p
            JOIN pg_namespace n ON p.pronamespace = n.oid
            WHERE p.prokind = 'f'
              AND n.nspname NOT IN ('pg_catalog', 'information_schema')
            ORDER BY n.nspname, p.proname
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new FunctionRow(
            SchemaName: r["schema_name"].ToString()!,
            FunctionName: r["function_name"].ToString()!,
            FunctionType: r["function_type"].ToString()!,
            Definition: r["definition"].ToString()!,
            LastModified: r["last_modified"] is DBNull ? null : Convert.ToDateTime(r["last_modified"])
        )).ToList();
    }

    public async Task<List<TriggerRow>> GetTriggersAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                t.trigger_schema AS schema_name,
                t.trigger_name,
                t.event_object_table AS parent_table,
                t.action_timing AS trigger_type,
                string_agg(t.event_manipulation, ', ' ORDER BY t.event_manipulation) AS trigger_events,
                true AS is_enabled,
                COALESCE(pg_get_triggerdef(pg_trigger.oid), '') AS definition
            FROM information_schema.triggers t
            JOIN pg_trigger ON pg_trigger.tgname = t.trigger_name
            JOIN pg_class c ON c.oid = pg_trigger.tgrelid AND c.relname = t.event_object_table
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = t.trigger_schema
            WHERE t.trigger_schema NOT IN ('pg_catalog', 'information_schema')
              AND NOT pg_trigger.tgisinternal
            GROUP BY t.trigger_schema, t.trigger_name, t.event_object_table,
                     t.action_timing, pg_trigger.oid
            ORDER BY t.trigger_schema, t.event_object_table, t.trigger_name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new TriggerRow(
            SchemaName: r["schema_name"].ToString()!,
            TriggerName: r["trigger_name"].ToString()!,
            ParentTable: r["parent_table"].ToString()!,
            TriggerType: r["trigger_type"].ToString()!,
            TriggerEvents: r["trigger_events"].ToString()!,
            IsEnabled: Convert.ToBoolean(r["is_enabled"]),
            Definition: r["definition"].ToString()!
        )).ToList();
    }

    public Task<List<SynonymRow>> GetSynonymsAsync(IDbProvider provider, CancellationToken ct) =>
        Task.FromResult<List<SynonymRow>>([]);

    public async Task<List<SequenceRow>> GetSequencesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                s.sequence_schema AS schema_name,
                s.sequence_name,
                s.data_type,
                COALESCE(s.start_value::bigint, 0) AS current_value,
                COALESCE(s.increment::bigint, 1) AS increment,
                COALESCE(s.minimum_value::bigint, 0) AS min_value,
                COALESCE(s.maximum_value::bigint, 0) AS max_value,
                s.cycle_option = 'YES' AS is_cycling
            FROM information_schema.sequences s
            WHERE s.sequence_schema NOT IN ('pg_catalog', 'information_schema')
            ORDER BY s.sequence_schema, s.sequence_name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new SequenceRow(
            SchemaName: r["schema_name"].ToString()!,
            SequenceName: r["sequence_name"].ToString()!,
            DataType: r["data_type"].ToString()!,
            CurrentValue: Convert.ToInt64(r["current_value"]),
            Increment: Convert.ToInt64(r["increment"]),
            MinValue: Convert.ToInt64(r["min_value"]),
            MaxValue: Convert.ToInt64(r["max_value"]),
            IsCycling: Convert.ToBoolean(r["is_cycling"])
        )).ToList();
    }

    public async Task<List<UdtRow>> GetUserDefinedTypesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                n.nspname AS schema_name,
                t.typname AS type_name,
                CASE t.typtype
                    WHEN 'c' THEN 'composite'
                    WHEN 'e' THEN 'enum'
                    ELSE t.typtype::text
                END AS base_type,
                false AS is_table_type,
                true AS is_nullable,
                NULL AS max_length,
                CASE t.typtype
                    WHEN 'e' THEN format('CREATE TYPE %I.%I AS ENUM (%s);', n.nspname, t.typname, (
                        SELECT string_agg(quote_literal(e.enumlabel), ', ' ORDER BY e.enumsortorder)
                        FROM pg_enum e WHERE e.enumtypid = t.oid))
                    WHEN 'c' THEN format('CREATE TYPE %I.%I AS (%s);', n.nspname, t.typname, (
                        SELECT string_agg(format('%I %s', a.attname, format_type(a.atttypid, a.atttypmod)), ', ' ORDER BY a.attnum)
                        FROM pg_attribute a WHERE a.attrelid = t.typrelid AND a.attnum > 0 AND NOT a.attisdropped))
                END AS definition
            FROM pg_type t
            JOIN pg_namespace n ON t.typnamespace = n.oid
            WHERE t.typtype IN ('c', 'e')
              AND n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND NOT EXISTS (
                  SELECT 1 FROM pg_class c
                  WHERE c.reltype = t.oid AND c.relkind IN ('r', 'v', 'm', 'p')
              )
            ORDER BY n.nspname, t.typname
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new UdtRow(
            SchemaName: r["schema_name"].ToString()!,
            TypeName: r["type_name"].ToString()!,
            BaseType: r["base_type"].ToString()!,
            IsTableType: Convert.ToBoolean(r["is_table_type"]),
            IsNullable: Convert.ToBoolean(r["is_nullable"]),
            MaxLength: r["max_length"] is DBNull ? null : Convert.ToInt32(r["max_length"]),
            Definition: r["definition"] as string
        )).ToList();
    }

    public Task<List<JobRow>> GetJobsAsync(IDbProvider provider, string databaseName, CancellationToken ct) =>
        Task.FromResult<List<JobRow>>([]);

    public async Task<List<RowCountRow>> GetRowCountsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT schema_name, table_name, row_count
            FROM (
                SELECT n.nspname AS schema_name, c.relname AS table_name,
                    -- a table without storage is empty; 0 or -1 otherwise means that it was never counted
                    CASE WHEN pg_relation_size(c.oid) = 0 THEN 0
                         WHEN c.reltuples > 0 THEN c.reltuples::bigint END AS row_count
                FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind = 'r' AND n.nspname NOT IN ('pg_catalog', 'information_schema')
            ) counts
            WHERE row_count IS NOT NULL
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new RowCountRow(
            r["schema_name"].ToString()!, r["table_name"].ToString()!, Convert.ToInt64(r["row_count"]))).ToList();
    }

    public async Task<List<ObjectDependencyRow>> GetObjectDependenciesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT DISTINCT
                src_ns.nspname AS from_schema,
                src_cl.relname AS from_name,
                CASE src_cl.relkind
                    WHEN 'v' THEN 'View'
                    WHEN 'r' THEN 'Table'
                    WHEN 'm' THEN 'Materialized View'
                    ELSE 'Other'
                END AS from_type,
                dep_ns.nspname AS to_schema,
                dep_cl.relname AS to_name,
                CASE dep_cl.relkind
                    WHEN 'r' THEN 'Table'
                    WHEN 'v' THEN 'View'
                    WHEN 'm' THEN 'Materialized View'
                    ELSE 'Other'
                END AS to_type,
                NULL AS to_database
            FROM pg_depend d
            JOIN pg_rewrite rw ON d.objid = rw.oid
            JOIN pg_class src_cl ON rw.ev_class = src_cl.oid
            JOIN pg_namespace src_ns ON src_cl.relnamespace = src_ns.oid
            JOIN pg_class dep_cl ON d.refobjid = dep_cl.oid
            JOIN pg_namespace dep_ns ON dep_cl.relnamespace = dep_ns.oid
            WHERE d.classid = 'pg_rewrite'::regclass
              AND d.deptype = 'n'
              AND src_cl.oid <> dep_cl.oid
              AND src_ns.nspname NOT IN ('pg_catalog', 'information_schema')
              AND dep_ns.nspname NOT IN ('pg_catalog', 'information_schema')
            ORDER BY from_schema, from_name, to_schema, to_name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ObjectDependencyRow(
            FromSchema: r["from_schema"].ToString()!,
            FromName: r["from_name"].ToString()!,
            FromType: r["from_type"].ToString()!,
            ToSchema: r["to_schema"].ToString()!,
            ToName: r["to_name"].ToString()!,
            ToType: r["to_type"].ToString()!,
            ToDatabase: r["to_database"] is DBNull ? null : r["to_database"].ToString()
        )).ToList();
    }

    private static string EscapeIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"") + "\"";

    public ColumnProfileLevel GetProfileLevel(string dataType) => dataType.ToLowerInvariant() switch
    {
        "smallint" or "integer" or "bigint" or "numeric" or "real" or "double precision" or "money"
            or "character" or "character varying" or "text" or "date"
            or "timestamp without time zone" or "timestamp with time zone"
            or "time without time zone" or "time with time zone"
            => ColumnProfileLevel.MinMax,
        "boolean" or "uuid" => ColumnProfileLevel.DistinctCount,
        _ => ColumnProfileLevel.NullCount
    };

    public string BuildCountSql(string schema, string table) =>
        $"SELECT COUNT(*) FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)}";

    public string BuildColumnProfileSql(string schema, string table, string column, bool canMinMax, string? dataType = null) =>
        canMinMax
            ? $"""
               SELECT
                   SUM(CASE WHEN {EscapeIdentifier(column)} IS NULL THEN 1 ELSE 0 END) AS "NullCount",
                   COUNT(DISTINCT {EscapeIdentifier(column)}) AS "DistinctCount",
                   CAST(MIN({EscapeIdentifier(column)}) AS VARCHAR(500)) AS "MinVal",
                   CAST(MAX({EscapeIdentifier(column)}) AS VARCHAR(500)) AS "MaxVal"
               FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)}
               """
            : $"""
               SELECT
                   SUM(CASE WHEN {EscapeIdentifier(column)} IS NULL THEN 1 ELSE 0 END) AS "NullCount",
                   COUNT(DISTINCT {EscapeIdentifier(column)}) AS "DistinctCount",
                   NULL AS "MinVal",
                   NULL AS "MaxVal"
               FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)}
               """;

    public string BuildNullCountSql(string schema, string table, string column) =>
        $"SELECT COUNT(*) FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)} WHERE {EscapeIdentifier(column)} IS NULL";
}
