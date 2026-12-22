using System.Data;
using System.Text.RegularExpressions;

namespace DbAnalyser.Providers.Oracle;

public class OracleCatalogQueries : ICatalogQueries
{
    /// <summary>Subquery for the schemas that belong to Oracle itself. PUBLIC owns the public synonyms but is not a user.</summary>
    internal const string SystemSchemas =
        "SELECT USERNAME FROM ALL_USERS WHERE ORACLE_MAINTAINED = 'Y' UNION ALL SELECT 'PUBLIC' FROM DUAL";

    /// <summary>Limits a query to the provider's selected schema, or to all non-system schemas if none is selected.</summary>
    internal static string SchemaFilter(IDbProvider provider, string ownerColumn)
        => provider is OracleProvider { Schema: not null }
            // A parameter, because Oracle prepares every new text again, which can take a second for catalog queries
            ? $"AND {ownerColumn} = :{OracleProvider.SchemaParameter}"
            : $"AND {ownerColumn} NOT IN ({SystemSchemas})";

    private static string EscapeIdentifier(string name) => $"\"{name}\"";

    public async Task<List<ColumnRow>> GetAllColumnsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT
                t.OWNER AS SchemaName,
                t.TABLE_NAME AS TableName,
                CASE WHEN EXISTS (SELECT 1 FROM ALL_MVIEWS m WHERE m.OWNER = t.OWNER AND m.MVIEW_NAME = t.TABLE_NAME)
                    THEN 'VIEW' ELSE ao.OBJECT_TYPE END AS ObjectType, -- a materialized view is also listed as a table
                t.COLUMN_NAME AS ColumnName,
                t.DATA_TYPE AS DataType,
                -- national types are declared in characters, DATA_LENGTH counts bytes
                CASE WHEN t.DATA_TYPE IN ('NVARCHAR2', 'NCHAR') THEN t.CHAR_LENGTH ELSE t.DATA_LENGTH END AS MaxLength,
                t.DATA_PRECISION AS Precision,
                t.DATA_SCALE AS Scale,
                CASE WHEN t.NULLABLE = 'Y' THEN 1 ELSE 0 END AS IsNullable,
                CASE WHEN pk.COLUMN_NAME IS NOT NULL THEN 1 ELSE 0 END AS IsPrimaryKey,
                CASE WHEN t.IDENTITY_COLUMN = 'YES' THEN 1 ELSE 0 END AS IsIdentity,
                CASE WHEN t.VIRTUAL_COLUMN = 'YES' THEN 1 ELSE 0 END AS IsComputed,
                t.DATA_DEFAULT AS DefaultValue,
                t.COLUMN_ID AS OrdinalPosition
            FROM ALL_TAB_COLS t
            JOIN ALL_OBJECTS ao ON t.OWNER = ao.OWNER AND t.TABLE_NAME = ao.OBJECT_NAME AND ao.OBJECT_TYPE IN ('TABLE', 'VIEW')
            LEFT JOIN (
                SELECT ac.OWNER, ac.TABLE_NAME, acc.COLUMN_NAME
                FROM ALL_CONSTRAINTS ac
                JOIN ALL_CONS_COLUMNS acc ON ac.CONSTRAINT_NAME = acc.CONSTRAINT_NAME AND ac.OWNER = acc.OWNER
                WHERE ac.CONSTRAINT_TYPE = 'P'
            ) pk ON t.OWNER = pk.OWNER AND t.TABLE_NAME = pk.TABLE_NAME AND t.COLUMN_NAME = pk.COLUMN_NAME
            WHERE t.HIDDEN_COLUMN = 'NO'
            {SchemaFilter(provider, "t.OWNER")}
            ORDER BY t.OWNER, t.TABLE_NAME, t.COLUMN_ID
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ColumnRow(
            Schema: r["SchemaName"].ToString()!,
            Table: r["TableName"].ToString()!,
            TableType: r["ObjectType"].ToString()! == "VIEW" ? "VIEW" : "BASE TABLE",
            Name: r["ColumnName"].ToString()!,
            DataType: r["DataType"].ToString()!,
            MaxLength: r["MaxLength"] is DBNull ? null : Convert.ToInt32(r["MaxLength"]),
            Precision: r["Precision"] is DBNull ? null : Convert.ToInt32(r["Precision"]),
            Scale: r["Scale"] is DBNull ? null : Convert.ToInt32(r["Scale"]),
            IsNullable: Convert.ToInt32(r["IsNullable"]) == 1,
            IsPrimaryKey: Convert.ToInt32(r["IsPrimaryKey"]) == 1,
            IsIdentity: Convert.ToInt32(r["IsIdentity"]) == 1,
            IsComputed: Convert.ToInt32(r["IsComputed"]) == 1,
            DefaultValue: r["DefaultValue"] is DBNull ? null : r["DefaultValue"].ToString()?.Trim(),
            OrdinalPosition: r["OrdinalPosition"] is DBNull ? 0 : Convert.ToInt32(r["OrdinalPosition"])
        )).ToList();
    }

    /// <summary>
    /// The columns of each index by owner and name. Descending and function-based columns have a generated name;
    /// their expression says what is indexed. It is a LONG, which cannot be aggregated in SQL.
    /// </summary>
    internal static async Task<ILookup<(string Owner, string Name), string>> ReadIndexColumnsAsync(IDbProvider provider, CancellationToken ct)
    {
        var rows = await provider.ExecuteQueryAsync($"""
            SELECT c.INDEX_OWNER, c.INDEX_NAME, c.COLUMN_NAME, c.DESCEND, e.COLUMN_EXPRESSION
            FROM ALL_IND_COLUMNS c
            LEFT JOIN ALL_IND_EXPRESSIONS e
                ON e.INDEX_OWNER = c.INDEX_OWNER AND e.INDEX_NAME = c.INDEX_NAME AND e.COLUMN_POSITION = c.COLUMN_POSITION
            WHERE 1=1
            {SchemaFilter(provider, "c.TABLE_OWNER")}
            ORDER BY c.INDEX_OWNER, c.INDEX_NAME, c.COLUMN_POSITION
            """, ct);
        return rows.Rows.Cast<DataRow>().ToLookup(
            r => (r["INDEX_OWNER"].ToString()!, r["INDEX_NAME"].ToString()!), IndexColumnText);
    }

    private static string IndexColumnText(DataRow row)
    {
        if (row["COLUMN_EXPRESSION"] is not string expression)
            return row["COLUMN_NAME"].ToString()!;
        if (row["DESCEND"].ToString() != "DESC")
            return expression;

        var isName = expression.Length > 2 && expression[0] == '"' && expression.IndexOf('"', 1) == expression.Length - 1;
        return $"{(isName ? expression[1..^1] : expression)} DESC";
    }

    public async Task<List<IndexRow>> GetAllIndexesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT
                i.TABLE_OWNER AS SchemaName,
                i.TABLE_NAME AS TableName,
                i.INDEX_NAME AS IndexName,
                i.INDEX_TYPE AS IndexType,
                CASE WHEN i.UNIQUENESS = 'UNIQUE' THEN 1 ELSE 0 END AS IsUnique,
                i.OWNER AS IndexOwner
            FROM ALL_INDEXES i
            WHERE 1=1
            {SchemaFilter(provider, "i.TABLE_OWNER")}
            ORDER BY i.TABLE_OWNER, i.TABLE_NAME, i.INDEX_NAME
            """, ct);

        var columns = await ReadIndexColumnsAsync(provider, ct);
        static (string, string) Key(DataRow r) => (r["IndexOwner"].ToString()!, r["IndexName"].ToString()!);

        // Indexes of large objects have no columns
        return data.Rows.Cast<DataRow>().Where(r => columns.Contains(Key(r))).Select(r => new IndexRow(
            SchemaName: r["SchemaName"].ToString()!,
            TableName: r["TableName"].ToString()!,
            IndexName: r["IndexName"].ToString()!,
            IndexType: r["IndexType"].ToString()!,
            IsUnique: Convert.ToInt32(r["IsUnique"]) == 1,
            IsClustered: false,
            // ", " separates the columns, so it must not appear within an expression
            Columns: string.Join(", ", columns[Key(r)].Select(column => column.Replace(", ", ",")))
        )).ToList();
    }

    public async Task<List<ForeignKeyRow>> GetAllForeignKeysAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT
                ac.OWNER AS FromSchema,
                ac.TABLE_NAME AS FromTable,
                acc_from.COLUMN_NAME AS FromColumn,
                ac_ref.OWNER AS ToSchema,
                ac_ref.TABLE_NAME AS ToTable,
                acc_to.COLUMN_NAME AS ToColumn,
                ac.CONSTRAINT_NAME AS FkName,
                ac.DELETE_RULE AS DeleteRule
            FROM ALL_CONSTRAINTS ac
            JOIN ALL_CONS_COLUMNS acc_from ON ac.CONSTRAINT_NAME = acc_from.CONSTRAINT_NAME AND ac.OWNER = acc_from.OWNER
            JOIN ALL_CONSTRAINTS ac_ref ON ac.R_CONSTRAINT_NAME = ac_ref.CONSTRAINT_NAME AND ac.R_OWNER = ac_ref.OWNER
            JOIN ALL_CONS_COLUMNS acc_to ON ac_ref.CONSTRAINT_NAME = acc_to.CONSTRAINT_NAME AND ac_ref.OWNER = acc_to.OWNER
                AND acc_from.POSITION = acc_to.POSITION
            WHERE ac.CONSTRAINT_TYPE = 'R'
            {SchemaFilter(provider, "ac.OWNER")}
            ORDER BY ac.OWNER, ac.TABLE_NAME, ac.CONSTRAINT_NAME
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new ForeignKeyRow(
            FkName: r["FkName"].ToString()!,
            FromSchema: r["FromSchema"].ToString()!,
            FromTable: r["FromTable"].ToString()!,
            FromColumn: r["FromColumn"].ToString()!,
            ToSchema: r["ToSchema"].ToString()!,
            ToTable: r["ToTable"].ToString()!,
            ToColumn: r["ToColumn"].ToString()!,
            DeleteRule: r["DeleteRule"]?.ToString() ?? "NO ACTION",
            UpdateRule: "NO ACTION" // Oracle doesn't support ON UPDATE CASCADE
        )).ToList();
    }

    public async Task<List<ViewRow>> GetAllViewsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT
                v.OWNER AS SchemaName,
                v.VIEW_NAME AS ViewName,
                v.TEXT AS Definition
            FROM ALL_VIEWS v
            WHERE 1=1
            {SchemaFilter(provider, "v.OWNER")}
            ORDER BY v.OWNER, v.VIEW_NAME
            """, ct);

        // The query is a LONG, which cannot be combined with the other views in SQL
        var materialized = await provider.ExecuteQueryAsync($"""
            SELECT m.OWNER, m.MVIEW_NAME, m.QUERY
            FROM ALL_MVIEWS m
            WHERE 1=1
            {SchemaFilter(provider, "m.OWNER")}
            ORDER BY m.OWNER, m.MVIEW_NAME
            """, ct);
        var materializedViews = materialized.Rows.Cast<DataRow>().Select(r => new ViewRow(
            Schema: r["OWNER"].ToString()!,
            Name: r["MVIEW_NAME"].ToString()!,
            Definition: $"CREATE MATERIALIZED VIEW \"{r["OWNER"]}\".\"{r["MVIEW_NAME"]}\" AS\n{r["QUERY"].ToString()?.Trim()}"));

        return data.Rows.Cast<DataRow>().Select(r => {
            var schema = r["SchemaName"].ToString()!;
            var name = r["ViewName"].ToString()!;
            var body = r["Definition"]?.ToString()?.Trim() ?? "";
            var definition = string.IsNullOrEmpty(body)
                ? $"-- No definition available for {schema}.{name}"
                : $"CREATE OR REPLACE VIEW \"{schema}\".\"{name}\" AS\n{body}";
            return new ViewRow(Schema: schema, Name: name, Definition: definition);
        }).Concat(materializedViews).ToList();
    }

    public async Task<List<StoredProcRow>> GetStoredProceduresAsync(IDbProvider provider, CancellationToken ct)
    {
        // Packages are listed here as well: they group procedures and functions and are called the same way
        var units = await GetProgramUnitsAsync(provider, "'PROCEDURE', 'PACKAGE'", "'PROCEDURE', 'PACKAGE', 'PACKAGE BODY'", ct);
        return units.Select(u => new StoredProcRow(u.Schema, u.Name, u.Definition, u.LastModified)).ToList();
    }

    public async Task<List<FunctionRow>> GetFunctionsAsync(IDbProvider provider, CancellationToken ct)
    {
        var units = await GetProgramUnitsAsync(provider, "'FUNCTION'", "'FUNCTION'", ct);
        return units.Select(u => new FunctionRow(u.Schema, u.Name, "FUNCTION", u.Definition, u.LastModified)).ToList();
    }

    private static async Task<List<(string Schema, string Name, string Definition, bool HasSource, DateTime? LastModified)>> GetProgramUnitsAsync(
        IDbProvider provider, string objectTypes, string sourceTypes, CancellationToken ct)
    {
        var objects = await provider.ExecuteQueryAsync($"""
            SELECT o.OWNER, o.OBJECT_NAME, o.LAST_DDL_TIME
            FROM ALL_OBJECTS o
            WHERE o.OBJECT_TYPE IN ({objectTypes})
            {SchemaFilter(provider, "o.OWNER")}
            ORDER BY o.OWNER, o.OBJECT_NAME
            """, ct);

        // 'PACKAGE' sorts before 'PACKAGE BODY', so the specification comes first.
        // Oracle stores the source without CREATE; a slash ends each unit.
        var source = await provider.ExecuteQueryAsync($"""
            SELECT s.OWNER, s.NAME, s.TYPE, s.TEXT
            FROM ALL_SOURCE s
            WHERE s.TYPE IN ({sourceTypes})
            {SchemaFilter(provider, "s.OWNER")}
            ORDER BY s.OWNER, s.NAME, s.TYPE, s.LINE
            """, ct);
        var definitions = source.Rows.Cast<DataRow>()
            .GroupBy(r => (r["OWNER"].ToString()!, r["NAME"].ToString()!))
            .ToDictionary(g => g.Key, g => string.Join("\n/\n\n", g
                .GroupBy(r => r["TYPE"].ToString())
                .Select(part => "CREATE OR REPLACE " + string.Concat(part.Select(r => r["TEXT"].ToString())).Trim())) + "\n/");

        return objects.Rows.Cast<DataRow>().Select(r =>
        {
            var schema = r["OWNER"].ToString()!;
            var name = r["OBJECT_NAME"].ToString()!;
            var definition = definitions.GetValueOrDefault((schema, name));
            return (schema, name,
                definition ?? $"-- No source available for {schema}.{name}", definition is not null,
                r["LAST_DDL_TIME"] is DBNull ? null : (DateTime?)Convert.ToDateTime(r["LAST_DDL_TIME"]));
        }).ToList();
    }

    public async Task<List<TriggerRow>> GetTriggersAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT
                t.OWNER AS SchemaName,
                t.TRIGGER_NAME AS TriggerName,
                t.TABLE_OWNER AS ParentSchema,
                t.TABLE_NAME AS ParentTable,
                t.TRIGGER_TYPE AS TriggerType,
                t.TRIGGERING_EVENT AS TriggerEvents,
                CASE WHEN t.STATUS = 'ENABLED' THEN 1 ELSE 0 END AS IsEnabled,
                t.TRIGGER_BODY AS Definition
            FROM ALL_TRIGGERS t
            WHERE 1=1
            {SchemaFilter(provider, "t.OWNER")}
            ORDER BY t.OWNER, t.TRIGGER_NAME
            """, ct);

        // TRIGGER_BODY has no header, so it is only used where the source is not available
        var sources = (await GetProgramUnitsAsync(provider, "'TRIGGER'", "'TRIGGER'", ct))
            .Where(u => u.HasSource).ToDictionary(u => (u.Schema, u.Name), u => u.Definition);

        return data.Rows.Cast<DataRow>().Select(r => new TriggerRow(
            SchemaName: r["SchemaName"].ToString()!,
            TriggerName: r["TriggerName"].ToString()!,
            ParentTable: r["ParentSchema"].ToString() == r["SchemaName"].ToString()
                ? r["ParentTable"].ToString()!
                : $"{r["ParentSchema"]}.{r["ParentTable"]}",
            TriggerType: r["TriggerType"].ToString()!,
            TriggerEvents: r["TriggerEvents"].ToString()!,
            IsEnabled: Convert.ToInt32(r["IsEnabled"]) == 1,
            Definition: sources.GetValueOrDefault((r["SchemaName"].ToString()!, r["TriggerName"].ToString()!))
                ?? r["Definition"]?.ToString() ?? ""
        )).ToList();
    }

    public async Task<List<SynonymRow>> GetSynonymsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT
                s.OWNER AS SchemaName,
                s.SYNONYM_NAME AS SynonymName,
                CASE WHEN s.TABLE_OWNER IS NOT NULL THEN s.TABLE_OWNER || '.' ELSE '' END || s.TABLE_NAME AS BaseObjectName
            FROM ALL_SYNONYMS s
            WHERE 1=1
            {SchemaFilter(provider, "s.OWNER")}
            ORDER BY s.OWNER, s.SYNONYM_NAME
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new SynonymRow(
            SchemaName: r["SchemaName"].ToString()!,
            SynonymName: r["SynonymName"].ToString()!,
            BaseObjectName: r["BaseObjectName"].ToString()!
        )).ToList();
    }

    public async Task<List<SequenceRow>> GetSequencesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT
                s.SEQUENCE_OWNER AS SchemaName,
                s.SEQUENCE_NAME AS SequenceName,
                'NUMBER' AS DataType,
                s.LAST_NUMBER AS CurrentValue,
                s.INCREMENT_BY AS IncrementBy,
                s.MIN_VALUE AS MinValue,
                s.MAX_VALUE AS MaxValue,
                CASE WHEN s.CYCLE_FLAG = 'Y' THEN 1 ELSE 0 END AS IsCycling
            FROM ALL_SEQUENCES s
            WHERE s.SEQUENCE_NAME NOT LIKE 'ISEQ$$%' -- created by Oracle for identity columns
            {SchemaFilter(provider, "s.SEQUENCE_OWNER")}
            ORDER BY s.SEQUENCE_OWNER, s.SEQUENCE_NAME
            """, ct);

        // Oracle NUMBER can hold up to 38 digits but SequenceRow uses long (max 19 digits).
        // Oracle's default MAX_VALUE for sequences is 10^28 which overflows Int64.
        // We cap at long.MaxValue — consider changing SequenceRow.MaxValue to decimal if exact values are needed.
        return data.Rows.Cast<DataRow>().Select(r => {
            long SafeToLong(object val, long fallback) {
                if (val is DBNull) return fallback;
                try { return Convert.ToInt64(val); }
                catch { return fallback; }
            }
            return new SequenceRow(
                SchemaName: r["SchemaName"].ToString()!,
                SequenceName: r["SequenceName"].ToString()!,
                DataType: "NUMBER",
                CurrentValue: SafeToLong(r["CurrentValue"], 0),
                Increment: SafeToLong(r["IncrementBy"], 1),
                MinValue: SafeToLong(r["MinValue"], 0),
                MaxValue: SafeToLong(r["MaxValue"], long.MaxValue),
                IsCycling: Convert.ToInt32(r["IsCycling"]) == 1
            );
        }).ToList();
    }

    public async Task<List<UdtRow>> GetUserDefinedTypesAsync(IDbProvider provider, CancellationToken ct)
    {
        var source = await GetProgramUnitsAsync(provider, "'TYPE'", "'TYPE', 'TYPE BODY'", ct);
        var kinds = await provider.ExecuteQueryAsync($"""
            SELECT t.OWNER, t.TYPE_NAME, t.TYPECODE, c.COLL_TYPE, c.UPPER_BOUND, c.LENGTH,
                CASE WHEN c.ELEM_TYPE_OWNER IS NOT NULL THEN c.ELEM_TYPE_OWNER || '.' END || c.ELEM_TYPE_NAME AS ELEMENT
            FROM ALL_TYPES t
            LEFT JOIN ALL_COLL_TYPES c ON c.OWNER = t.OWNER AND c.TYPE_NAME = t.TYPE_NAME
            WHERE t.TYPE_NAME NOT LIKE 'SYS\_PLSQL\_%' ESCAPE '\' AND t.TYPE_NAME NOT LIKE 'SYSTP%' -- created by Oracle
            {SchemaFilter(provider, "t.OWNER")}
            ORDER BY t.OWNER, t.TYPE_NAME
            """, ct);

        return kinds.Rows.Cast<DataRow>().Select(r =>
        {
            var schema = r["OWNER"].ToString()!;
            var name = r["TYPE_NAME"].ToString()!;
            var isTable = r["COLL_TYPE"].ToString() == "TABLE";
            var baseType = r["COLL_TYPE"] is DBNull
                ? r["TYPECODE"].ToString()!.ToLowerInvariant()
                : isTable ? $"table of {r["ELEMENT"]}" : $"varray({r["UPPER_BOUND"]}) of {r["ELEMENT"]}";
            return new UdtRow(schema, name, baseType, isTable, IsNullable: true,
                MaxLength: r["LENGTH"] is DBNull ? null : Convert.ToInt32(r["LENGTH"]),
                Definition: source.FirstOrDefault(s => s.Schema == schema && s.Name == name).Definition);
        }).ToList();
    }

    public async Task<List<JobRow>> GetJobsAsync(IDbProvider provider, string databaseName, CancellationToken ct)
    {
        // A job either says itself what to run and when, or refers to a program and a schedule
        var data = await provider.ExecuteQueryAsync($"""
            SELECT j.OWNER, j.JOB_NAME, j.COMMENTS, j.ENABLED,
                NVL(j.JOB_TYPE, p.PROGRAM_TYPE) AS ACTION_TYPE,
                NVL(j.JOB_ACTION, p.PROGRAM_ACTION) AS ACTION,
                NVL(j.REPEAT_INTERVAL, s.REPEAT_INTERVAL) AS REPEAT_INTERVAL,
                TO_CHAR(j.START_DATE, 'YYYY-MM-DD HH24:MI:SS TZR') AS START_DATE,
                CAST(j.LAST_START_DATE AS DATE) AS LAST_RUN
            FROM ALL_SCHEDULER_JOBS j
            LEFT JOIN ALL_SCHEDULER_PROGRAMS p ON p.OWNER = j.PROGRAM_OWNER AND p.PROGRAM_NAME = j.PROGRAM_NAME
            LEFT JOIN ALL_SCHEDULER_SCHEDULES s ON s.OWNER = j.SCHEDULE_OWNER AND s.SCHEDULE_NAME = j.SCHEDULE_NAME
            WHERE 1=1
            {SchemaFilter(provider, "j.OWNER")}
            ORDER BY j.OWNER, j.JOB_NAME
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r =>
        {
            var owner = r["OWNER"].ToString()!;
            var name = r["JOB_NAME"].ToString()!;
            var type = r["ACTION_TYPE"].ToString()!;
            var action = r["ACTION"].ToString()!;
            var comments = r["COMMENTS"].ToString()!;
            var enabled = r["ENABLED"].ToString() == "TRUE";
            var repeat = r["REPEAT_INTERVAL"] as string;
            var start = r["START_DATE"] as string;

            static string Quote(string text) => $"'{text.Replace("'", "''")}'";
            var arguments = new List<string>
            {
                $"job_name => {Quote($"\"{owner}\".\"{name}\"")}",
                $"job_type => {Quote(type)}",
                $"job_action => {Quote(action)}",
                // Always given, because without them Oracle cannot tell which CREATE_JOB is meant
                $"start_date => {(start is null ? "NULL" : $"TO_TIMESTAMP_TZ({Quote(start)}, 'YYYY-MM-DD HH24:MI:SS TZR')")}",
                $"repeat_interval => {(repeat is null ? "NULL" : Quote(repeat))}"
            };
            if (comments.Length > 0) arguments.Add($"comments => {Quote(comments)}");
            arguments.Add($"enabled => {(enabled ? "TRUE" : "FALSE")}");

            return new JobRow(
                JobName: name,
                Description: comments,
                IsEnabled: enabled,
                Steps: [new JobStepRow(1, name, type, owner, action)],
                LastRunDate: r["LAST_RUN"] is DBNull ? null : Convert.ToDateTime(r["LAST_RUN"]),
                ScheduleDescription: repeat ?? (start is null ? null : $"once, {start}"),
                Definition: $"BEGIN\n    DBMS_SCHEDULER.CREATE_JOB(\n        {string.Join(",\n        ", arguments)});\nEND;\n/\n");
        }).ToList();
    }

    public async Task<List<RowCountRow>> GetRowCountsAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT OWNER AS schema_name, TABLE_NAME AS table_name, NUM_ROWS AS row_count
            FROM ALL_TABLES
            WHERE NUM_ROWS IS NOT NULL
            {SchemaFilter(provider, "OWNER")}
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => new RowCountRow(
            r["schema_name"].ToString()!, r["table_name"].ToString()!, Convert.ToInt64(r["row_count"]))).ToList();
    }

    public async Task<List<ObjectDependencyRow>> GetObjectDependenciesAsync(IDbProvider provider, CancellationToken ct)
    {
        var data = await provider.ExecuteQueryAsync($"""
            SELECT
                d.OWNER AS FromSchema,
                d.NAME AS FromName,
                d.TYPE AS FromType,
                d.REFERENCED_OWNER AS ToSchema,
                d.REFERENCED_NAME AS ToName,
                CASE WHEN EXISTS (SELECT 1 FROM ALL_MVIEWS m WHERE m.OWNER = d.REFERENCED_OWNER AND m.MVIEW_NAME = d.REFERENCED_NAME)
                    THEN 'MATERIALIZED VIEW' ELSE d.REFERENCED_TYPE END AS ToType
            FROM ALL_DEPENDENCIES d
            WHERE (d.REFERENCED_OWNER != d.OWNER OR d.REFERENCED_NAME != d.NAME)
            AND d.REFERENCED_OWNER NOT IN ({SystemSchemas})
            {SchemaFilter(provider, "d.OWNER")}
            ORDER BY d.OWNER, d.NAME
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r =>
        {
            var fromType = MapOracleObjectType(r["FromType"].ToString()!);
            var toType = MapOracleObjectType(r["ToType"].ToString()!);
            return new ObjectDependencyRow(
                FromSchema: r["FromSchema"].ToString()!,
                FromName: r["FromName"].ToString()!,
                FromType: fromType,
                ToSchema: r["ToSchema"].ToString()!,
                ToName: r["ToName"].ToString()!,
                ToType: toType,
                ToDatabase: null
            );
        }).ToList();
    }

    private static string MapOracleObjectType(string oracleType) => oracleType switch
    {
        "TABLE" => "Table",
        "VIEW" => "View",
        "MATERIALIZED VIEW" => "View",
        "PROCEDURE" => "Procedure",
        "FUNCTION" => "Function",
        "TRIGGER" => "Trigger",
        "PACKAGE" => "Procedure",
        "PACKAGE BODY" => "Procedure",
        "SYNONYM" => "Synonym",
        "SEQUENCE" => "Sequence",
        "TYPE" => "Type",
        _ => "Table"
    };

    public ColumnProfileLevel GetProfileLevel(string dataType) => BaseType(dataType) switch
    {
        "NUMBER" or "FLOAT" or "BINARY_FLOAT" or "BINARY_DOUBLE"
            or "CHAR" or "NCHAR" or "VARCHAR2" or "NVARCHAR2"
            or "DATE" or "TIMESTAMP" or "TIMESTAMP WITH TIME ZONE" or "TIMESTAMP WITH LOCAL TIME ZONE"
            => ColumnProfileLevel.MinMax,
        "BOOLEAN" => ColumnProfileLevel.DistinctCount,
        _ => ColumnProfileLevel.NullCount
    };

    // Oracle includes the precision in the name, e.g. "TIMESTAMP(6) WITH TIME ZONE"
    private static string BaseType(string dataType) =>
        Regex.Replace(dataType, @"\(\d+\)", "").ToUpperInvariant();

    public string BuildCountSql(string schema, string table)
        => $"SELECT COUNT(*) FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)}";

    public string BuildColumnProfileSql(string schema, string table, string column, bool canMinMax, string? dataType = null)
    {
        var name = EscapeIdentifier(column);

        // A plain cast uses the session's date format, which can drop the time and the century
        var dateFormat = BaseType(dataType ?? "") switch
        {
            "DATE" or "TIMESTAMP" or "TIMESTAMP WITH LOCAL TIME ZONE" => "YYYY-MM-DD HH24:MI:SS",
            "TIMESTAMP WITH TIME ZONE" => "YYYY-MM-DD HH24:MI:SS TZH:TZM",
            _ => null
        };
        string AsText(string value) => dateFormat is null
            ? $"CAST({value} AS VARCHAR2(500))"
            : $"TO_CHAR({value}, '{dateFormat}')";

        var minMax = canMinMax
            ? $"{AsText($"MIN({name})")} AS MinVal, {AsText($"MAX({name})")} AS MaxVal"
            : "NULL AS MinVal, NULL AS MaxVal";

        return $"""
            SELECT
                SUM(CASE WHEN {name} IS NULL THEN 1 ELSE 0 END) AS NullCount,
                COUNT(DISTINCT {name}) AS DistinctCount,
                {minMax}
            FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)}
            """;
    }

    public string BuildNullCountSql(string schema, string table, string column)
        => $"SELECT COUNT(*) FROM {EscapeIdentifier(schema)}.{EscapeIdentifier(table)} WHERE {EscapeIdentifier(column)} IS NULL";
}
