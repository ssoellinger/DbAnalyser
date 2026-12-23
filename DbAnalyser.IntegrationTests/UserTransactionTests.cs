using DbAnalyser.Providers;
using DbAnalyser.Providers.PostgreSql;
using DbAnalyser.Providers.SqlServer;

namespace DbAnalyser.IntegrationTests;

/// <summary>What the user is told about a transaction must be what happened in the database.</summary>
public class UserTransactionTests
{
    /// <summary>Only uses temporary tables, because the configured server may be a real one.</summary>
    [SqlServerFact]
    public Task SqlServer_NothingRunsAfterAnErrorEndedTheTransaction() =>
        AssertNothingRunsAfterAsync("SELECT CAST('x' AS date)", "is rolled back");

    [SqlServerFact]
    public Task SqlServer_NothingRunsAfterARollbackInTheSql() => AssertNothingRunsAfterAsync("ROLLBACK", null);

    private static async Task AssertNothingRunsAfterAsync(string sql, string? error)
    {
        await using var provider = new SqlServerProvider();
        var transaction = await BeginAsync(provider, new TestFixture().ConnectionString!);
        await RunAsync(transaction, "CREATE TABLE #t (v int)");

        if (error is null)
            Assert.Contains((await RunAsync(transaction, sql)).Messages, m => m.Contains("ended by this SQL"));
        else
            Assert.Contains(error, (await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(transaction, sql))).Message);

        Assert.Equal(TransactionState.Ended, transaction.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(transaction, "SELECT 1"));
        await Assert.ThrowsAsync<InvalidOperationException>(transaction.CommitAsync);
        await Assert.ThrowsAsync<InvalidOperationException>(transaction.RollbackAsync);
    }

    [SqlServerFact]
    public Task SqlServer_DoesNotClaimARollbackAfterACommitInTheSql() =>
        AssertNothingRunsAfterAsync("COMMIT; SELECT * FROM does_not_exist", "Check whether");

    [SqlServerFact]
    public async Task SqlServer_CommitDoesNotDisturbARunningStatement()
    {
        await using var provider = new SqlServerProvider();
        var transaction = await BeginAsync(provider, new TestFixture().ConnectionString!);

        var running = RunAsync(transaction, "WAITFOR DELAY '00:00:04'");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(transaction.CommitAsync);
        Assert.Contains("still running", error.Message);
        await running;

        Assert.Equal(TransactionState.Active, transaction.State);
        await transaction.CommitAsync();
    }

    [SqlServerFact]
    public async Task SqlServer_CancellingKeepsTheTransaction()
    {
        await using var provider = new SqlServerProvider();
        var transaction = await BeginAsync(provider, new TestFixture().ConnectionString!);
        await RunAsync(transaction, "CREATE TABLE #t (v int); INSERT #t VALUES (1)");

        using var cancel = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<Exception>(() => transaction.ExecuteAsync("WAITFOR DELAY '00:00:20'", 10, 30, cancel.Token));

        Assert.Equal(TransactionState.Active, await transaction.GetSettledStateAsync());
        Assert.Equal(1, (await RunAsync(transaction, "SELECT v FROM #t")).ResultSets[0].Rows[0][0]);
        await transaction.CommitAsync();
    }

    [PostgresFact]
    public async Task PostgreSql_ReportsAFailedTransaction_InsteadOfCommittingNothing()
    {
        var connection = new TestFixture().PostgresConnectionString!;
        await using var provider = new PostgreSqlProvider();
        var transaction = await BeginAsync(provider, connection);
        await RunAsync(transaction, "SELECT 1");
        Assert.Equal(TransactionState.Active, transaction.State);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(transaction, "SELECT * FROM does_not_exist"));
        Assert.Contains("only be rolled back", error.Message);
        Assert.Equal(TransactionState.Failed, transaction.State);
        await Assert.ThrowsAsync<InvalidOperationException>(transaction.CommitAsync);
        await transaction.RollbackAsync();

        transaction = await BeginAsync(provider, connection);
        using var cancel = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<Exception>(() => transaction.ExecuteAsync("SELECT pg_sleep(20)", 10, 30, cancel.Token));
        Assert.Equal(TransactionState.Failed, await transaction.GetSettledStateAsync());
    }

    [PostgresFact]
    public async Task PostgreSql_KeepsWhatWasCommitted_AndNoticesACommitInTheSql()
    {
        var connection = new TestFixture().PostgresConnectionString!;
        await using var provider = new PostgreSqlProvider();
        var name = $"dba_{Guid.NewGuid():N}"[..14];
        try
        {
            var transaction = await BeginAsync(provider, connection);
            await RunAsync(transaction, $"CREATE TABLE {name} (v integer); INSERT INTO {name} VALUES (1)");
            await transaction.CommitAsync();

            transaction = await BeginAsync(provider, connection);
            await RunAsync(transaction, $"INSERT INTO {name} VALUES (2); COMMIT");
            Assert.Equal(TransactionState.Ended, transaction.State);
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(transaction, $"INSERT INTO {name} VALUES (3)"));

            Assert.Equal(2L, (await provider.ExecuteQueryFullAsync($"SELECT count(*) FROM {name}", connection)).ResultSets[0].Rows[0][0]);
        }
        finally
        {
            await provider.ExecuteQueryFullAsync($"DROP TABLE IF EXISTS {name}", connection);
        }
    }

    private static async Task<UserTransaction> BeginAsync(IDbProvider provider, string connection) =>
        new(provider, await provider.BeginTransactionAsync(connection), null);

    private static Task<QueryExecutionResult> RunAsync(UserTransaction transaction, string sql) =>
        transaction.ExecuteAsync(sql, 10, 30, CancellationToken.None);
}
