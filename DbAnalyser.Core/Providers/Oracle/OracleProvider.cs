using System.Collections.Concurrent;
using System.Data;
using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.Providers.Oracle;

public class OracleProvider : IDbProvider
{
    private OracleConnection? _connection;
    private string _connectionString = string.Empty;
    private string _userSchema = string.Empty;
    private readonly ConcurrentDictionary<string, (OracleConnection Connection, OracleTransaction Transaction)> _transactions = new();

    public string ConnectionString => _connectionString;

    /// <summary>Schema that catalog queries are limited to, or null for all accessible user schemas.</summary>
    public string? Schema { get; private set; }

    public string DatabaseName => Schema ?? _connection?.Database ?? string.Empty;
    public string DefaultQueryDatabase => Schema ?? _userSchema;
    public string ServerName => _connection?.DataSource ?? string.Empty;

    public async Task ConnectAsync(string connectionString, CancellationToken ct = default)
    {
        _connectionString = connectionString;
        (var plain, Schema) = OracleSchemaScope.Parse(connectionString);
        _connection = await OpenAsync(plain, null, ct);
        _userSchema = (await ExecuteScalarAsync("SELECT SYS_CONTEXT('USERENV', 'SESSION_USER') FROM DUAL", ct))?.ToString() ?? string.Empty;
    }

    /// <summary>Opens a connection for the user's own statements, where unqualified names belong to the selected schema.</summary>
    private static Task<OracleConnection> OpenForQueriesAsync(string connectionString, CancellationToken ct)
    {
        var (plain, schema) = OracleSchemaScope.Parse(connectionString);
        return OpenAsync(plain, schema, ct);
    }

    private static async Task<OracleConnection> OpenAsync(string connectionString, string? schema, CancellationToken ct)
    {
        var conn = new OracleConnection(connectionString);
        try
        {
            await conn.OpenAsync(ct);

            // Pooled connections keep the schema of their last use, so it is also set when none is selected
            await using var cmd = new OracleCommand("""
                BEGIN
                    EXECUTE IMMEDIATE 'ALTER SESSION SET CURRENT_SCHEMA = ' ||
                        DBMS_ASSERT.ENQUOTE_NAME(NVL(:name, SYS_CONTEXT('USERENV', 'SESSION_USER')), FALSE);
                END;
                """.ReplaceLineEndings("\n"), conn);
            cmd.Parameters.Add(new OracleParameter("name", (object?)schema ?? DBNull.Value));
            await cmd.ExecuteNonQueryAsync(ct);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    public Task ChangeDatabaseAsync(string databaseName, CancellationToken ct = default)
    {
        // Oracle doesn't support changing databases — schemas are accessed via fully qualified names
        Schema = string.IsNullOrEmpty(databaseName) ? null : databaseName;
        return Task.CompletedTask;
    }

    /// <summary>Name of the query parameter that stands for the selected <see cref="Schema"/>.</summary>
    internal const string SchemaParameter = "selected_schema";

    public Task<DataTable> ExecuteQueryAsync(string sql, CancellationToken ct = default) =>
        ExecuteQueryAsync(sql, Schema is not null && sql.Contains($":{SchemaParameter}")
            ? new() { [SchemaParameter] = Schema }
            : [], ct);

    public async Task<DataTable> ExecuteQueryAsync(string sql, Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        if (_connection is null)
            throw new InvalidOperationException("Not connected. Call ConnectAsync first.");

        await using var cmd = new OracleCommand(sql, _connection);
        cmd.CommandTimeout = 300;
        cmd.InitialLONGFetchSize = -1; // Fetch entire LONG columns (needed for ALL_VIEWS.TEXT etc.)
        cmd.BindByName = true;
        foreach (var (key, value) in parameters)
            cmd.Parameters.Add(new OracleParameter(key, value));

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var table = new DataTable();
        table.Load(reader);
        return table;
    }

    public async Task<object?> ExecuteScalarAsync(string sql, CancellationToken ct = default)
    {
        if (_connection is null)
            throw new InvalidOperationException("Not connected. Call ConnectAsync first.");

        await using var cmd = new OracleCommand(sql, _connection);
        cmd.CommandTimeout = 300;

        var result = await cmd.ExecuteScalarAsync(ct);
        return result == DBNull.Value ? null : result;
    }

    public Task<List<DataTable>> ExecuteQueryMultipleAsync(string sql, int maxRows = 1000, int timeoutSeconds = 30, CancellationToken ct = default)
        => ExecuteQueryMultipleAsync(sql, _connectionString, maxRows, timeoutSeconds, ct);

    public async Task<List<DataTable>> ExecuteQueryMultipleAsync(string sql, string connectionStringOverride, int maxRows = 1000, int timeoutSeconds = 30, CancellationToken ct = default)
    {
        await using var conn = await OpenForQueriesAsync(connectionStringOverride, ct);

        return await RunScriptAsync(conn, sql, maxRows, timeoutSeconds, [], ct);
    }

    public async Task<QueryExecutionResult> ExecuteQueryFullAsync(string sql, string connectionString, int maxRows = 1000, int timeoutSeconds = 30, bool showPlan = false, bool showStats = false, CancellationToken ct = default)
    {
        var messages = new List<string>();
        // Plan mode: EXPLAIN PLAN FOR + DBMS_XPLAN
        if (showPlan)
        {
            var statements = OracleStatement.Split(sql);
            if (statements.Count != 1)
            {
                messages.Add("The execution plan is shown for one statement at a time. Select a single statement.");
                return new QueryExecutionResult([], messages);
            }

            try
            {
                await using var planConn = await OpenForQueriesAsync(connectionString, ct);

                await using var explainCmd = new OracleCommand($"EXPLAIN PLAN FOR {statements[0]}", planConn) { CommandTimeout = timeoutSeconds };
                await explainCmd.ExecuteNonQueryAsync(ct);

                await using var planCmd = new OracleCommand("SELECT PLAN_TABLE_OUTPUT FROM TABLE(DBMS_XPLAN.DISPLAY())", planConn) { CommandTimeout = timeoutSeconds };
                await using var planReader = await planCmd.ExecuteReaderAsync(ct);

                var planLines = new List<string>();
                while (await planReader.ReadAsync(ct))
                {
                    if (planReader.FieldCount > 0)
                        planLines.Add(planReader.GetString(0));
                }

                return new QueryExecutionResult([], messages, string.Join("\n", planLines));
            }
            catch (Exception ex)
            {
                messages.Add($"Execution plan failed: {ex.Message}");
                return new QueryExecutionResult([], messages);
            }
        }

        // Normal execution
        await using var conn = await OpenForQueriesAsync(connectionString, ct);

        Dictionary<string, long>? before = null;
        if (showStats)
        {
            await ReadSessionStatisticsAsync(conn, ct); // parses the query, so that its cost is not counted below
            before = await ReadSessionStatisticsAsync(conn, ct);
            if (before is null)
                messages.Add("IO statistics are not available: this user may not read V$MYSTAT and V$STATNAME. "
                    + "A database administrator can allow it with GRANT SELECT ANY DICTIONARY.");
        }

        var results = await RunScriptAsync(conn, sql, maxRows, timeoutSeconds, messages, ct);

        if (before is not null && await ReadSessionStatisticsAsync(conn, ct) is { } after)
            messages.AddRange(SessionStatistics.Select(name =>
                $"IO: {name} = {after.GetValueOrDefault(name) - before.GetValueOrDefault(name)}"));

        return new QueryExecutionResult(results, messages);
    }

    /// <summary>Runs one statement after the other, because Oracle accepts only one at a time.</summary>
    private static async Task<List<DataTable>> RunScriptAsync(
        OracleConnection conn, string script, int maxRows, int timeoutSeconds, List<string> messages, CancellationToken ct)
    {
        var results = new List<DataTable>();
        var statements = OracleStatement.Split(script);
        var programs = new List<CreatedProgram>();
        for (var i = 0; i < statements.Count; i++)
        {
            try
            {
                await using var cmd = new OracleCommand(statements[i], conn) { CommandTimeout = timeoutSeconds };
                await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.KeyInfo, ct);
                results.AddRange(await ReaderColumnHelper.ReadResultSetsAsync(reader, maxRows, ct));
                ReaderColumnHelper.AddRecordsAffectedMessage(reader, messages);
            }
            catch (OracleException ex) when (statements.Count > 1 && !ct.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    $"Statement {i + 1} of {statements.Count} failed, the ones after it were not run. {ex.Message}", ex);
            }

            if (OracleStatement.FindCreatedProgram(statements[i]) is { } program && !programs.Contains(program))
                programs.Add(program);
        }
        await AddCompileErrorsAsync(conn, programs, messages, ct);

        if (statements.Count <= 1) return results;

        // A script of several statements only shows those that return something
        var tables = results.Where(t => t.Columns.Count > 0).ToList();
        return tables.Count > 0 ? tables : results.Take(1).ToList();
    }

    /// <summary>
    /// Reports the created programs that do not compile. Oracle creates them anyway and says so only in ALL_ERRORS.
    /// A script may create a program before the one it needs, so these are compiled again as long as that helps.
    /// </summary>
    private static async Task AddCompileErrorsAsync(OracleConnection conn, List<CreatedProgram> programs, List<string> messages, CancellationToken ct)
    {
        var failed = await FindFailedAsync(programs);
        while (programs.Count > 1 && failed.Count > 0)
        {
            foreach (var (program, _) in failed)
                await TryCompileAsync(conn, program, ct);

            var remaining = await FindFailedAsync(failed.Select(f => f.Program));
            var helped = remaining.Count < failed.Count;
            failed = remaining;
            if (!helped) break;
        }

        messages.AddRange(failed.Select(f => $"{f.Program.Type} {f.Program.Name} was created, but has errors:\n{string.Join("\n", f.Errors)}"));

        async Task<List<(CreatedProgram Program, List<string> Errors)>> FindFailedAsync(IEnumerable<CreatedProgram> candidates)
        {
            var result = new List<(CreatedProgram, List<string>)>();
            foreach (var program in candidates)
            {
                var errors = await ReadCompileErrorsAsync(conn, program, ct);
                if (errors.Count > 0) result.Add((program, errors));
            }
            return result;
        }
    }

    private static async Task TryCompileAsync(OracleConnection conn, CreatedProgram program, CancellationToken ct)
    {
        var owner = program.Owner is null ? "" : $"\"{program.Owner}\".";
        var isBody = program.Type.EndsWith(" BODY");
        var type = isBody ? program.Type[..^" BODY".Length] : program.Type;
        var part = isBody ? " BODY" : type is "PACKAGE" or "TYPE" ? " SPECIFICATION" : "";
        await using var cmd = new OracleCommand($"ALTER {type} {owner}\"{program.Name}\" COMPILE{part}", conn);
        try
        {
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (OracleException) when (!ct.IsCancellationRequested)
        {
            // Not allowed, for example. The errors of the program are still reported.
        }
    }

    private static async Task<List<string>> ReadCompileErrorsAsync(OracleConnection conn, CreatedProgram program, CancellationToken ct)
    {
        await using var cmd = new OracleCommand("""
            SELECT LINE, POSITION, TEXT FROM ALL_ERRORS
            WHERE OWNER = NVL(:owner, SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA')) AND NAME = :name AND TYPE = :type AND ATTRIBUTE = 'ERROR'
            ORDER BY SEQUENCE
            """, conn) { BindByName = true };
        cmd.Parameters.Add("owner", (object?)program.Owner ?? DBNull.Value);
        cmd.Parameters.Add("name", program.Name);
        cmd.Parameters.Add("type", program.Type);

        var errors = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            errors.Add($"line {reader.GetValue(0)}, column {reader.GetValue(1)}: {reader.GetString(2).Trim()}");
        return errors;
    }

    private static readonly string[] SessionStatistics =
    [
        "session logical reads", "physical reads", "db block changes", "redo size",
        "table scan rows gotten", "table fetch by rowid", "sorts (memory)", "sorts (disk)"
    ];

    /// <summary>Totals of the connection so far, or null if the user may not read them.</summary>
    private static async Task<Dictionary<string, long>?> ReadSessionStatisticsAsync(OracleConnection conn, CancellationToken ct)
    {
        await using var cmd = new OracleCommand($"""
            SELECT n.NAME, s.VALUE FROM V$MYSTAT s JOIN V$STATNAME n ON n.STATISTIC# = s.STATISTIC#
            WHERE n.NAME IN ({string.Join(", ", SessionStatistics.Select(name => $"'{name}'"))})
            """, conn);
        try
        {
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var statistics = new Dictionary<string, long>();
            while (await reader.ReadAsync(ct))
                statistics[reader.GetString(0)] = Convert.ToInt64(reader.GetValue(1));
            return statistics;
        }
        catch (OracleException ex) when (ex.Number is 942 or 1031) // no access
        {
            return null;
        }
    }

    public async Task<string> BeginTransactionAsync(string connectionString, CancellationToken ct = default)
    {
        var conn = await OpenForQueriesAsync(connectionString, ct);
        var txn = conn.BeginTransaction();
        var txnId = Guid.NewGuid().ToString("N")[..12];
        _transactions[txnId] = (conn, txn);
        return txnId;
    }

    public async Task CommitTransactionAsync(string txnId, CancellationToken ct = default)
    {
        if (!_transactions.TryRemove(txnId, out var entry))
            throw new InvalidOperationException($"Transaction '{txnId}' not found.");
        await using (entry.Connection)
            entry.Transaction.Commit();
    }

    public async Task RollbackTransactionAsync(string txnId, CancellationToken ct = default)
    {
        if (!_transactions.TryRemove(txnId, out var entry))
            throw new InvalidOperationException($"Transaction '{txnId}' not found.");
        await using (entry.Connection)
            entry.Transaction.Rollback();
    }

    public async Task<QueryExecutionResult> ExecuteInTransactionAsync(string txnId, string sql, int maxRows = 1000, int timeoutSeconds = 30, CancellationToken ct = default)
    {
        if (!_transactions.TryGetValue(txnId, out var entry))
            throw new InvalidOperationException($"Transaction '{txnId}' not found.");

        var messages = new List<string>();

        var results = await RunScriptAsync(entry.Connection, sql, maxRows, timeoutSeconds, messages, ct);
        return new QueryExecutionResult(results, messages);
    }

    /// <summary>Oracle is always in a transaction, also after a COMMIT in the SQL. Only a lost connection ends it.</summary>
    public Task<TransactionState> GetTransactionStateAsync(string txnId) => Task.FromResult(
        _transactions.TryGetValue(txnId, out var entry) && entry.Connection.State == ConnectionState.Open
            ? TransactionState.Active : TransactionState.Ended);

    public async Task RollbackAllTransactionsAsync()
    {
        foreach (var txnId in _transactions.Keys.ToList())
        {
            if (_transactions.TryRemove(txnId, out var entry))
            {
                try { entry.Transaction.Rollback(); } catch { }
                try { await entry.Connection.DisposeAsync(); } catch { }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await RollbackAllTransactionsAsync();
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
    }
}
