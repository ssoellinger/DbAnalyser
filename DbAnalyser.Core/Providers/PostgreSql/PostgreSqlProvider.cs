using System.Collections.Concurrent;
using System.Data;
using Npgsql;

namespace DbAnalyser.Providers.PostgreSql;

public class PostgreSqlProvider : IDbProvider
{
    private NpgsqlDataSource? _dataSource;
    private NpgsqlConnection? _connection;
    private string _connectionString = string.Empty;
    private readonly ConcurrentDictionary<string, (NpgsqlConnection Connection, NpgsqlTransaction Transaction)> _transactions = new();

    public string ConnectionString => _connectionString;
    public string DatabaseName => _connection?.Database ?? string.Empty;
    public string ServerName => _connection?.Host ?? string.Empty;

    public async Task ConnectAsync(string connectionString, CancellationToken ct = default)
    {
        _connectionString = connectionString;
        _dataSource = NpgsqlDataSource.Create(connectionString);

        // Keep one connection open for metadata (DatabaseName, ServerName)
        _connection = await _dataSource.OpenConnectionAsync(ct);
    }

    public async Task ChangeDatabaseAsync(string databaseName, CancellationToken ct = default)
    {
        if (_connection is null)
            throw new InvalidOperationException("Not connected. Call ConnectAsync first.");
        await _connection.ChangeDatabaseAsync(databaseName, ct);
    }

    public async Task<DataTable> ExecuteQueryAsync(string sql, CancellationToken ct = default)
    {
        if (_dataSource is null)
            throw new InvalidOperationException("Not connected. Call ConnectAsync first.");

        // Each query gets its own pooled connection — safe for parallel execution
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.CommandTimeout = 300;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var table = new DataTable();
        table.Load(reader);
        return table;
    }

    public async Task<object?> ExecuteScalarAsync(string sql, CancellationToken ct = default)
    {
        if (_dataSource is null)
            throw new InvalidOperationException("Not connected. Call ConnectAsync first.");

        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.CommandTimeout = 300;

        var result = await cmd.ExecuteScalarAsync(ct);
        return result == DBNull.Value ? null : result;
    }

    public Task<List<DataTable>> ExecuteQueryMultipleAsync(string sql, int maxRows = 1000, int timeoutSeconds = 30, CancellationToken ct = default)
        => ExecuteQueryMultipleAsync(sql, _connectionString, maxRows, timeoutSeconds, ct);

    public async Task<List<DataTable>> ExecuteQueryMultipleAsync(string sql, string connectionStringOverride, int maxRows = 1000, int timeoutSeconds = 30, CancellationToken ct = default)
    {
        await using var ds = NpgsqlDataSource.Create(connectionStringOverride);
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.CommandTimeout = timeoutSeconds;

        await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.KeyInfo, ct);
        var results = await ReaderColumnHelper.ReadResultSetsAsync(reader, maxRows, ct);

        return results;
    }

    public async Task<QueryExecutionResult> ExecuteQueryFullAsync(string sql, string connectionString, int maxRows = 1000, int timeoutSeconds = 30, bool showPlan = false, bool showStats = false, CancellationToken ct = default)
    {
        var messages = new List<string>();

        // Plan-only mode: return only the plan
        if (showPlan)
        {
            // EXPLAIN only covers the first statement, the ones after it would really run
            if (SqlScript.HasSeveralStatements(sql, "postgresql"))
            {
                messages.Add("The execution plan is shown for one statement at a time. Select a single statement.");
                return new QueryExecutionResult([], messages);
            }

            await using var planDs = NpgsqlDataSource.Create(connectionString);
            await using var planConn = await planDs.OpenConnectionAsync(ct);
            await using var readOnly = await planConn.BeginTransactionAsync(ct); // never committed
            await using (var readOnlyCmd = new NpgsqlCommand("SET TRANSACTION READ ONLY", planConn, readOnly))
                await readOnlyCmd.ExecuteNonQueryAsync(ct);
            await using var planCmd = new NpgsqlCommand($"EXPLAIN {sql}", planConn, readOnly) { CommandTimeout = timeoutSeconds };
            await using var planReader = await planCmd.ExecuteReaderAsync(ct);

            var planLines = new List<string>();
            while (await planReader.ReadAsync(ct))
            {
                if (planReader.FieldCount > 0)
                    planLines.Add(planReader.GetString(0));
            }

            return new QueryExecutionResult([], messages, string.Join("\n", planLines));
        }

        // Normal execution
        await using var ds = NpgsqlDataSource.Create(connectionString);
        await using var conn = await ds.OpenConnectionAsync(ct);
        conn.Notice += (_, e) => {
            if (!string.IsNullOrWhiteSpace(e.Notice.MessageText))
                messages.Add(e.Notice.MessageText);
        };

        if (maxRows < int.MaxValue && SqlScript.IsPlainQuery(sql, "postgresql"))
        {
            // Stopping early undoes what the query wrote. The SQL does not show whether a view calls a function
            // that writes, but in a read-only transaction the database does
            try
            {
                await using var readOnly = await conn.BeginTransactionAsync(ct);
                await using (var readOnlyCmd = new NpgsqlCommand("SET TRANSACTION READ ONLY", conn, readOnly))
                    await readOnlyCmd.ExecuteNonQueryAsync(ct);
                return await ReadAsync(stopEarly: true);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ReadOnlySqlTransaction)
            {
                messages.Clear();
            }
        }
        return await ReadAsync(stopEarly: false);

        async Task<QueryExecutionResult> ReadAsync(bool stopEarly)
        {
            await using var cmd = new NpgsqlCommand(sql, conn) { CommandTimeout = timeoutSeconds };
            await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.KeyInfo, ct);
            var results = await ReaderColumnHelper.ReadResultSetsAsync(reader, maxRows, ct, stopEarly ? cmd.Cancel : null);

            ReaderColumnHelper.AddRecordsAffectedMessage(reader, messages);

            return new QueryExecutionResult(results, messages);
        }
    }

    public async Task<string> BeginTransactionAsync(string connectionString, CancellationToken ct = default)
    {
        var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        var txn = await conn.BeginTransactionAsync(ct);
        var txnId = Guid.NewGuid().ToString("N")[..12];
        await using (var cmd = new NpgsqlCommand($"SELECT set_config('{TransactionSetting}', '{txnId}', true)", conn, txn))
            await cmd.ExecuteNonQueryAsync(ct);
        _transactions[txnId] = (conn, txn);
        return txnId;
    }

    public async Task CommitTransactionAsync(string txnId, CancellationToken ct = default)
    {
        if (!_transactions.TryRemove(txnId, out var entry))
            throw new InvalidOperationException($"Transaction '{txnId}' not found.");
        await using (entry.Connection)
            await entry.Transaction.CommitAsync(ct);
    }

    public async Task RollbackTransactionAsync(string txnId, CancellationToken ct = default)
    {
        if (!_transactions.TryRemove(txnId, out var entry))
            throw new InvalidOperationException($"Transaction '{txnId}' not found.");
        await using (entry.Connection)
            await entry.Transaction.RollbackAsync(ct);
    }

    public async Task<QueryExecutionResult> ExecuteInTransactionAsync(string txnId, string sql, int maxRows = 1000, int timeoutSeconds = 30, CancellationToken ct = default)
    {
        if (!_transactions.TryGetValue(txnId, out var entry))
            throw new InvalidOperationException($"Transaction '{txnId}' not found.");

        var messages = new List<string>();
        void AddMessage(object sender, NpgsqlNoticeEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(e.Notice.MessageText))
                messages.Add(e.Notice.MessageText);
        }

        entry.Connection.Notice += AddMessage;
        try
        {
            await using var cmd = new NpgsqlCommand(sql, entry.Connection, entry.Transaction) { CommandTimeout = timeoutSeconds };
            await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.KeyInfo, ct);
            var results = await ReaderColumnHelper.ReadResultSetsAsync(reader, maxRows, ct);

            ReaderColumnHelper.AddRecordsAffectedMessage(reader, messages);

            return new QueryExecutionResult(results, messages);
        }
        finally
        {
            entry.Connection.Notice -= AddMessage;
        }
    }

    /// <summary>A setting that is only valid in the transaction shows whether it is still the same one.</summary>
    private const string TransactionSetting = "dbanalyser.transaction";

    public async Task<TransactionState> GetTransactionStateAsync(string txnId)
    {
        if (!_transactions.TryGetValue(txnId, out var entry) || entry.Connection.State != ConnectionState.Open)
            return TransactionState.Ended;
        try
        {
            await using var cmd = new NpgsqlCommand($"SELECT current_setting('{TransactionSetting}', true)", entry.Connection);
            return await cmd.ExecuteScalarAsync() as string == txnId ? TransactionState.Active : TransactionState.Ended;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            return TransactionState.Failed;
        }
    }

    public async Task RollbackAllTransactionsAsync()
    {
        foreach (var txnId in _transactions.Keys.ToList())
        {
            if (_transactions.TryRemove(txnId, out var entry))
            {
                try { await entry.Transaction.RollbackAsync(); } catch { }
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
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
            _dataSource = null;
        }
    }
}
