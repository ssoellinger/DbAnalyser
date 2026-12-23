using System.Data;

namespace DbAnalyser.Providers.SqlServer;

public class SqlServerCatalogQueries : ICatalogQueries
{
    public async Task<List<ColumnRow>> GetAllColumnsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                c.TABLE_SCHEMA,
                c.TABLE_NAME,
                t.TABLE_TYPE,
                c.COLUMN_NAME,
                c.DATA_TYPE,
                c.CHARACTER_MAXIMUM_LENGTH,
                c.NUMERIC_PRECISION,
                c.NUMERIC_SCALE,
                c.IS_NULLABLE,
                ISNULL(c.COLUMN_DEFAULT, (
                    SELECT cc.definition + CASE WHEN cc.is_persisted = 1 THEN ' PERSISTED' ELSE '' END
                    FROM sys.computed_columns cc
                    WHERE cc.object_id = OBJECT_ID(QUOTENAME(c.TABLE_SCHEMA) + '.' + QUOTENAME(c.TABLE_NAME)) AND cc.name = c.COLUMN_NAME
                )) AS COLUMN_DEFAULT,
                c.ORDINAL_POSITION,
                CASE WHEN pk.COLUMN_NAME IS NOT NULL THEN 1 ELSE 0 END AS IS_PRIMARY_KEY,
                COLUMNPROPERTY(OBJECT_ID(QUOTENAME(c.TABLE_SCHEMA) + '.' + QUOTENAME(c.TABLE_NAME)), c.COLUMN_NAME, 'IsIdentity') AS IS_IDENTITY,
                COLUMNPROPERTY(OBJECT_ID(QUOTENAME(c.TABLE_SCHEMA) + '.' + QUOTENAME(c.TABLE_NAME)), c.COLUMN_NAME, 'IsComputed') AS IS_COMPUTED
            FROM INFORMATION_SCHEMA.COLUMNS c
            JOIN INFORMATION_SCHEMA.TABLES t
                ON c.TABLE_SCHEMA = t.TABLE_SCHEMA AND c.TABLE_NAME = t.TABLE_NAME
            LEFT JOIN (
                SELECT tc.TABLE_SCHEMA, tc.TABLE_NAME, ku.COLUMN_NAME
                FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS tc
                JOIN INFORMATION_SCHEMA.KEY_COLUMN_USAGE ku
                    ON tc.CONSTRAINT_NAME = ku.CONSTRAINT_NAME
                    AND tc.TABLE_SCHEMA = ku.TABLE_SCHEMA
                WHERE tc.CONSTRAINT_TYPE = 'PRIMARY KEY'
            ) pk ON c.TABLE_SCHEMA = pk.TABLE_SCHEMA
                AND c.TABLE_NAME = pk.TABLE_NAME
                AND c.COLUMN_NAME = pk.COLUMN_NAME
            ORDER BY c.TABLE_SCHEMA, c.TABLE_NAME, c.ORDINAL_POSITION
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ColumnRow(
            Schema: r["TABLE_SCHEMA"].ToString()!,
            Table: r["TABLE_NAME"].ToString()!,
            TableType: r["TABLE_TYPE"].ToString()!,
            Name: r["COLUMN_NAME"].ToString()!,
            DataType: r["DATA_TYPE"].ToString()!,
            MaxLength: r["CHARACTER_MAXIMUM_LENGTH"] as int?,
            Precision: r["NUMERIC_PRECISION"] is DBNull ? null : Convert.ToInt32(r["NUMERIC_PRECISION"]),
            Scale: r["NUMERIC_SCALE"] is DBNull ? null : Convert.ToInt32(r["NUMERIC_SCALE"]),
            IsNullable: r["IS_NULLABLE"].ToString() == "YES",
            IsPrimaryKey: Convert.ToInt32(r["IS_PRIMARY_KEY"]) == 1,
            IsIdentity: Convert.ToInt32(r["IS_IDENTITY"]) == 1,
            IsComputed: Convert.ToInt32(r["IS_COMPUTED"]) == 1,
            DefaultValue: r["COLUMN_DEFAULT"] as string,
            OrdinalPosition: Convert.ToInt32(r["ORDINAL_POSITION"])
        )).ToList();
    }

    public async Task<List<IndexRow>> GetAllIndexesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                s.name AS SchemaName,
                t.name AS TableName,
                i.name AS IndexName,
                i.type_desc AS IndexType,
                i.is_unique AS IsUnique,
                CASE WHEN i.type = 1 THEN 1 ELSE 0 END AS IsClustered,
                STUFF((SELECT ', ' + c2.name
                       FROM sys.index_columns ic2
                       JOIN sys.columns c2 ON ic2.object_id = c2.object_id AND ic2.column_id = c2.column_id
                       WHERE ic2.object_id = i.object_id AND ic2.index_id = i.index_id
                         AND (ic2.is_included_column = 0 OR i.type IN (5, 6)) -- columnstore indexes have no key
                       ORDER BY ic2.key_ordinal
                       FOR XML PATH('')), 1, 2, '') AS Columns,
                CASE WHEN i.type NOT IN (5, 6) THEN
                    STUFF((SELECT ', ' + c2.name
                           FROM sys.index_columns ic2
                           JOIN sys.columns c2 ON ic2.object_id = c2.object_id AND ic2.column_id = c2.column_id
                           WHERE ic2.object_id = i.object_id AND ic2.index_id = i.index_id AND ic2.is_included_column = 1
                           ORDER BY ic2.index_column_id
                           FOR XML PATH('')), 1, 2, '') END AS IncludedColumns,
                i.filter_definition AS Filter
            FROM sys.indexes i
            JOIN sys.tables t ON i.object_id = t.object_id
            JOIN sys.schemas s ON t.schema_id = s.schema_id
            WHERE i.name IS NOT NULL
            ORDER BY s.name, t.name, i.name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new IndexRow(
            SchemaName: r["SchemaName"].ToString()!,
            TableName: r["TableName"].ToString()!,
            IndexName: r["IndexName"].ToString()!,
            IndexType: r["IndexType"].ToString()!,
            IsUnique: Convert.ToBoolean(r["IsUnique"]),
            IsClustered: Convert.ToInt32(r["IsClustered"]) == 1,
            Columns: r["Columns"].ToString()!,
            IncludedColumns: r["IncludedColumns"] as string,
            Filter: r["Filter"] as string
        )).ToList();
    }

    public async Task<List<ForeignKeyRow>> GetAllForeignKeysAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                fk.name AS FK_NAME,
                OBJECT_SCHEMA_NAME(fk.parent_object_id) AS FromSchema,
                OBJECT_NAME(fk.parent_object_id) AS FromTable,
                cp.name AS FromColumn,
                OBJECT_SCHEMA_NAME(fk.referenced_object_id) AS ToSchema,
                OBJECT_NAME(fk.referenced_object_id) AS ToTable,
                cr.name AS ToColumn,
                fk.delete_referential_action_desc AS DeleteRule,
                fk.update_referential_action_desc AS UpdateRule
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
            JOIN sys.columns cp ON fkc.parent_object_id = cp.object_id AND fkc.parent_column_id = cp.column_id
            JOIN sys.columns cr ON fkc.referenced_object_id = cr.object_id AND fkc.referenced_column_id = cr.column_id
            ORDER BY OBJECT_SCHEMA_NAME(fk.parent_object_id), OBJECT_NAME(fk.parent_object_id), fk.name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ForeignKeyRow(
            FkName: r["FK_NAME"].ToString()!,
            FromSchema: r["FromSchema"].ToString()!,
            FromTable: r["FromTable"].ToString()!,
            FromColumn: r["FromColumn"].ToString()!,
            ToSchema: r["ToSchema"].ToString()!,
            ToTable: r["ToTable"].ToString()!,
            ToColumn: r["ToColumn"].ToString()!,
            DeleteRule: r["DeleteRule"].ToString()!,
            UpdateRule: r["UpdateRule"].ToString()!
        )).ToList();
    }

    public async Task<List<ViewRow>> GetAllViewsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                v.TABLE_SCHEMA,
                v.TABLE_NAME,
                ISNULL(m.definition, '') AS Definition
            FROM INFORMATION_SCHEMA.VIEWS v
            LEFT JOIN sys.sql_modules m
                ON m.object_id = OBJECT_ID(QUOTENAME(v.TABLE_SCHEMA) + '.' + QUOTENAME(v.TABLE_NAME))
            ORDER BY v.TABLE_SCHEMA, v.TABLE_NAME
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ViewRow(
            r["TABLE_SCHEMA"].ToString()!,
            r["TABLE_NAME"].ToString()!,
            r["Definition"].ToString()!
        )).ToList();
    }

    public async Task<List<StoredProcRow>> GetStoredProceduresAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                s.name AS SchemaName,
                p.name AS ProcedureName,
                ISNULL(m.definition, '') AS Definition,
                p.modify_date AS LastModified
            FROM sys.procedures p
            JOIN sys.schemas s ON p.schema_id = s.schema_id
            LEFT JOIN sys.sql_modules m ON p.object_id = m.object_id
            WHERE p.is_ms_shipped = 0
            ORDER BY s.name, p.name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new StoredProcRow(
            SchemaName: r["SchemaName"].ToString()!,
            ProcedureName: r["ProcedureName"].ToString()!,
            Definition: r["Definition"].ToString()!,
            LastModified: r["LastModified"] as DateTime?
        )).ToList();
    }

    public async Task<List<FunctionRow>> GetFunctionsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                s.name AS SchemaName,
                o.name AS FunctionName,
                CASE o.type
                    WHEN 'FN' THEN 'Scalar'
                    WHEN 'IF' THEN 'Inline Table'
                    WHEN 'TF' THEN 'Table'
                    ELSE o.type_desc
                END AS FunctionType,
                ISNULL(m.definition, '') AS Definition,
                o.modify_date AS LastModified
            FROM sys.objects o
            JOIN sys.schemas s ON o.schema_id = s.schema_id
            LEFT JOIN sys.sql_modules m ON o.object_id = m.object_id
            WHERE o.type IN ('FN', 'IF', 'TF')
              AND o.is_ms_shipped = 0
            ORDER BY s.name, o.name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new FunctionRow(
            SchemaName: r["SchemaName"].ToString()!,
            FunctionName: r["FunctionName"].ToString()!,
            FunctionType: r["FunctionType"].ToString()!,
            Definition: r["Definition"].ToString()!,
            LastModified: r["LastModified"] as DateTime?
        )).ToList();
    }

    public async Task<List<TriggerRow>> GetTriggersAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                s.name AS SchemaName,
                tr.name AS TriggerName,
                OBJECT_NAME(tr.parent_id) AS ParentTable,
                CASE WHEN tr.is_instead_of_trigger = 1 THEN 'INSTEAD OF' ELSE 'AFTER' END AS TriggerType,
                STUFF((
                    SELECT ', ' + type_desc
                    FROM sys.trigger_events te
                    WHERE te.object_id = tr.object_id
                    FOR XML PATH(''), TYPE
                ).value('.', 'NVARCHAR(MAX)'), 1, 2, '') AS TriggerEvents,
                CAST(CASE WHEN tr.is_disabled = 0 THEN 1 ELSE 0 END AS BIT) AS IsEnabled,
                ISNULL(m.definition, '') AS Definition
            FROM sys.triggers tr
            JOIN sys.objects o ON tr.parent_id = o.object_id
            JOIN sys.schemas s ON o.schema_id = s.schema_id
            LEFT JOIN sys.sql_modules m ON tr.object_id = m.object_id
            WHERE tr.parent_class = 1
            ORDER BY s.name, OBJECT_NAME(tr.parent_id), tr.name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new TriggerRow(
            SchemaName: r["SchemaName"].ToString()!,
            TriggerName: r["TriggerName"].ToString()!,
            ParentTable: r["ParentTable"].ToString()!,
            TriggerType: r["TriggerType"].ToString()!,
            TriggerEvents: r["TriggerEvents"].ToString()!,
            IsEnabled: Convert.ToBoolean(r["IsEnabled"]),
            Definition: r["Definition"].ToString()!
        )).ToList();
    }

    public async Task<List<SynonymRow>> GetSynonymsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                s.name AS SchemaName,
                syn.name AS SynonymName,
                syn.base_object_name AS BaseObjectName
            FROM sys.synonyms syn
            JOIN sys.schemas s ON syn.schema_id = s.schema_id
            ORDER BY s.name, syn.name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new SynonymRow(
            SchemaName: r["SchemaName"].ToString()!,
            SynonymName: r["SynonymName"].ToString()!,
            BaseObjectName: r["BaseObjectName"].ToString()!
        )).ToList();
    }

    public async Task<List<SequenceRow>> GetSequencesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                s.name AS SchemaName,
                seq.name AS SequenceName,
                TYPE_NAME(seq.system_type_id) AS DataType,
                CAST(seq.current_value AS BIGINT) AS CurrentValue,
                CAST(seq.increment AS BIGINT) AS Increment,
                CAST(seq.minimum_value AS BIGINT) AS MinValue,
                CAST(seq.maximum_value AS BIGINT) AS MaxValue,
                seq.is_cycling AS IsCycling
            FROM sys.sequences seq
            JOIN sys.schemas s ON seq.schema_id = s.schema_id
            ORDER BY s.name, seq.name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new SequenceRow(
            SchemaName: r["SchemaName"].ToString()!,
            SequenceName: r["SequenceName"].ToString()!,
            DataType: r["DataType"].ToString()!,
            CurrentValue: Convert.ToInt64(r["CurrentValue"]),
            Increment: Convert.ToInt64(r["Increment"]),
            MinValue: Convert.ToInt64(r["MinValue"]),
            MaxValue: Convert.ToInt64(r["MaxValue"]),
            IsCycling: Convert.ToBoolean(r["IsCycling"])
        )).ToList();
    }

    public async Task<List<UdtRow>> GetUserDefinedTypesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT
                s.name AS SchemaName,
                t.name AS TypeName,
                CASE
                    WHEN t.is_table_type = 1 THEN 'table'
                    ELSE TYPE_NAME(t.system_type_id)
                END AS BaseType,
                t.is_table_type AS IsTableType,
                t.is_nullable AS IsNullable,
                t.max_length AS MaxLength
            FROM sys.types t
            JOIN sys.schemas s ON t.schema_id = s.schema_id
            WHERE t.is_user_defined = 1
            ORDER BY s.name, t.name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new UdtRow(
            SchemaName: r["SchemaName"].ToString()!,
            TypeName: r["TypeName"].ToString()!,
            BaseType: r["BaseType"].ToString()!,
            IsTableType: Convert.ToBoolean(r["IsTableType"]),
            IsNullable: Convert.ToBoolean(r["IsNullable"]),
            MaxLength: r["MaxLength"] is DBNull ? null : Convert.ToInt32(r["MaxLength"])
        )).ToList();
    }

    public async Task<List<JobRow>> GetJobsAsync(IDbProvider provider, string databaseName, CancellationToken ct)
    {
        try
        {
            var data = await provider.ExecuteQueryAsync("""
                SELECT
                    j.name AS JobName,
                    ISNULL(j.description, '') AS Description,
                    j.enabled AS IsEnabled,
                    js.step_id AS StepId,
                    js.step_name AS StepName,
                    js.subsystem AS SubsystemType,
                    ISNULL(js.database_name, '') AS DatabaseName,
                    ISNULL(js.command, '') AS Command,
                    jh.LastRunDate,
                    STUFF((
                        SELECT ', ' + ss.name
                        FROM msdb.dbo.sysjobschedules jsc
                        JOIN msdb.dbo.sysschedules ss ON jsc.schedule_id = ss.schedule_id
                        WHERE jsc.job_id = j.job_id
                        FOR XML PATH(''), TYPE
                    ).value('.', 'NVARCHAR(MAX)'), 1, 2, '') AS ScheduleDescription
                FROM msdb.dbo.sysjobs j
                JOIN msdb.dbo.sysjobsteps js ON j.job_id = js.job_id
                LEFT JOIN (
                    SELECT job_id, MAX(
                        CAST(CAST(run_date AS VARCHAR) AS DATETIME)
                    ) AS LastRunDate
                    FROM msdb.dbo.sysjobhistory
                    WHERE step_id = 0
                    GROUP BY job_id
                ) jh ON j.job_id = jh.job_id
                WHERE js.database_name = @dbName
                   OR js.command LIKE '%' + @dbName + '%'
                ORDER BY j.name, js.step_id
                """, new Dictionary<string, object> { ["@dbName"] = databaseName }, ct);

            var jobs = new Dictionary<string, (JobRow Job, List<JobStepRow> Steps)>(
                StringComparer.OrdinalIgnoreCase);

            foreach (DataRow r in data.Rows)
            {
                var jobName = r["JobName"].ToString()!;
                var step = new JobStepRow(
                    StepId: Convert.ToInt32(r["StepId"]),
                    StepName: r["StepName"].ToString()!,
                    SubsystemType: r["SubsystemType"].ToString()!,
                    DatabaseName: r["DatabaseName"] is DBNull ? null : r["DatabaseName"].ToString(),
                    Command: r["Command"].ToString()!);

                if (!jobs.TryGetValue(jobName, out var entry))
                {
                    var job = new JobRow(
                        JobName: jobName,
                        Description: r["Description"].ToString()!,
                        IsEnabled: Convert.ToBoolean(r["IsEnabled"]),
                        Steps: [],
                        LastRunDate: r["LastRunDate"] is DBNull ? null : Convert.ToDateTime(r["LastRunDate"]),
                        ScheduleDescription: r["ScheduleDescription"] is DBNull ? null : r["ScheduleDescription"].ToString());
                    jobs[jobName] = (job, [step]);
                }
                else
                {
                    entry.Steps.Add(step);
                }
            }

            return jobs.Values.Select(e => e.Job with { Steps = e.Steps }).ToList();
        }
        catch
        {
            // msdb not accessible (Azure SQL, permissions, etc.) — skip silently
            return [];
        }
    }

    public async Task<List<RowCountRow>> GetRowCountsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT s.name AS schema_name, t.name AS table_name, SUM(p.rows) AS row_count
            FROM sys.tables t
            JOIN sys.schemas s ON s.schema_id = t.schema_id
            JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
            GROUP BY s.name, t.name
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new RowCountRow(
            r["schema_name"].ToString()!, r["table_name"].ToString()!, Convert.ToInt64(r["row_count"]))).ToList();
    }

    public async Task<List<ObjectDependencyRow>> GetObjectDependenciesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync("""
            SELECT DISTINCT
                OBJECT_SCHEMA_NAME(d.referencing_id) AS FromSchema,
                OBJECT_NAME(d.referencing_id) AS FromName,
                CASE o1.type
                    WHEN 'V' THEN 'View'
                    WHEN 'P' THEN 'Procedure'
                    WHEN 'FN' THEN 'Function'
                    WHEN 'IF' THEN 'Function'
                    WHEN 'TF' THEN 'Function'
                    WHEN 'TR' THEN 'Trigger'
                    ELSE o1.type_desc
                END AS FromType,
                target.SchemaName AS ToSchema,
                d.referenced_entity_name AS ToName,
                CASE ISNULL(o2.type, 'U')
                    WHEN 'U' THEN 'Table'
                    WHEN 'V' THEN 'View'
                    WHEN 'P' THEN 'Procedure'
                    WHEN 'FN' THEN 'Function'
                    WHEN 'IF' THEN 'Function'
                    WHEN 'TF' THEN 'Function'
                    ELSE ISNULL(o2.type_desc, 'Table')
                END AS ToType,
                d.referenced_database_name AS ToDatabase
            FROM sys.sql_expression_dependencies d
            JOIN sys.objects o1 ON d.referencing_id = o1.object_id
            -- A name without a schema is searched in the schema of the object first
            CROSS APPLY (SELECT CASE
                    WHEN d.referenced_schema_name IS NOT NULL THEN d.referenced_schema_name
                    WHEN d.referenced_database_name IS NULL
                        AND OBJECT_ID(QUOTENAME(OBJECT_SCHEMA_NAME(d.referencing_id)) + '.' + QUOTENAME(d.referenced_entity_name)) IS NOT NULL
                        THEN OBJECT_SCHEMA_NAME(d.referencing_id)
                    ELSE 'dbo' END AS SchemaName) target
            LEFT JOIN sys.objects o2
                ON o2.object_id = OBJECT_ID(QUOTENAME(target.SchemaName) + '.' + QUOTENAME(d.referenced_entity_name))
            WHERE o1.type IN ('V', 'P', 'FN', 'IF', 'TF', 'TR')
              AND d.referenced_entity_name IS NOT NULL
              AND OBJECT_NAME(d.referencing_id) IS NOT NULL
            ORDER BY FromSchema, FromName, ToSchema, ToName
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ObjectDependencyRow(
            FromSchema: r["FromSchema"].ToString()!,
            FromName: r["FromName"].ToString()!,
            FromType: r["FromType"].ToString()!,
            ToSchema: r["ToSchema"].ToString()!,
            ToName: r["ToName"].ToString()!,
            ToType: r["ToType"].ToString()!,
            ToDatabase: r["ToDatabase"] is DBNull ? null : r["ToDatabase"].ToString()
        )).ToList();
    }

    private static string EscapeIdentifier(string identifier) =>
        "[" + identifier.Replace("]", "]]") + "]";

    public ColumnProfileLevel GetProfileLevel(string dataType) => dataType.ToLowerInvariant() switch
    {
        "int" or "bigint" or "smallint" or "tinyint" or "decimal" or "numeric" or "float" or "real"
            or "money" or "smallmoney" or "char" or "varchar" or "nchar" or "nvarchar"
            or "date" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" or "time"
            => ColumnProfileLevel.MinMax,
        "bit" or "uniqueidentifier" => ColumnProfileLevel.DistinctCount,
        // Includes text and ntext, which SQL Server cannot compare
        _ => ColumnProfileLevel.NullCount
    };

    public string BuildCountSql(string schema, string table) =>
        $"SELECT COUNT(*) FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)}";

    public string BuildColumnProfileSql(string schema, string table, string column, bool canMinMax, string? dataType = null) =>
        canMinMax
            ? $"""
               SELECT
                   SUM(CASE WHEN {EscapeIdentifier(column)} IS NULL THEN 1 ELSE 0 END) AS NullCount,
                   COUNT(DISTINCT {EscapeIdentifier(column)}) AS DistinctCount,
                   CAST(MIN({EscapeIdentifier(column)}) AS NVARCHAR(500)) AS MinVal,
                   CAST(MAX({EscapeIdentifier(column)}) AS NVARCHAR(500)) AS MaxVal
               FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)}
               """
            : $"""
               SELECT
                   SUM(CASE WHEN {EscapeIdentifier(column)} IS NULL THEN 1 ELSE 0 END) AS NullCount,
                   COUNT(DISTINCT {EscapeIdentifier(column)}) AS DistinctCount,
                   NULL AS MinVal,
                   NULL AS MaxVal
               FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)}
               """;

    public string BuildNullCountSql(string schema, string table, string column) =>
        $"SELECT COUNT(*) FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)} WHERE {EscapeIdentifier(column)} IS NULL";
}
