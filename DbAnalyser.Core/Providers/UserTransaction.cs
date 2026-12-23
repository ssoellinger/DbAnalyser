namespace DbAnalyser.Providers;

public enum TransactionState
{
    Active,

    /// <summary>PostgreSQL only accepts a rollback after an error. It answers a commit with a rollback, without an error.</summary>
    Failed,

    /// <summary>Committed or rolled back, also by the database itself. Statements that still run on the connection take effect at once.</summary>
    Ended
}

/// <summary>
/// A transaction that the user opened. The database can end it on its own, for example after an error,
/// so its state is checked around every statement: nothing may run outside of it unnoticed.
/// </summary>
/// <param name="database">Where it was started, or null for the default database of the connection.</param>
public sealed class UserTransaction(IDbProvider provider, string id, string? database)
{
    /// <summary>Long enough for the database to stop a statement that was just cancelled.</summary>
    private static readonly TimeSpan MaximumWait = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _lock = new(1, 1);

    public string Id => id;
    public string? Database => database;
    public TransactionState State { get; private set; } = TransactionState.Active;

    public async Task<QueryExecutionResult> ExecuteAsync(string sql, int maxRows, int timeoutSeconds, CancellationToken ct)
    {
        await EnterAsync();
        try
        {
            await RefreshStateAsync();
            if (State == TransactionState.Ended)
                throw new InvalidOperationException("The transaction is no longer open, so nothing was run.");

            QueryExecutionResult result;
            try
            {
                result = await provider.ExecuteInTransactionAsync(id, sql, maxRows, timeoutSeconds, ct);
            }
            catch (Exception ex)
            {
                await RefreshStateAsync();
                if (ct.IsCancellationRequested || State == TransactionState.Active) throw;
                throw new InvalidOperationException(ex.Message + (State == TransactionState.Ended
                    ? "\nThe transaction has ended. " + (sql.Contains("COMMIT", StringComparison.OrdinalIgnoreCase)
                        ? "Check whether its changes were saved before you run them again."
                        : "What was changed in it is rolled back.")
                    : "\nAfter this error the transaction can only be rolled back."), ex);
            }

            await RefreshStateAsync();
            if (State == TransactionState.Ended)
                result.Messages.Add("The transaction was ended by this SQL. What you run from now on takes effect at once.");
            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task CommitAsync()
    {
        await EnterAsync();
        try
        {
            await RefreshStateAsync();
            if (State == TransactionState.Ended)
                throw new InvalidOperationException("The transaction was already ended by the database, so there was nothing left to commit.");
            if (State == TransactionState.Failed)
                throw new InvalidOperationException("The transaction cannot be committed, because a statement in it failed or was cancelled. Roll it back.");

            State = TransactionState.Ended; // also if it fails: the connection is closed then, which rolls back
            await provider.CommitTransactionAsync(id);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task RollbackAsync()
    {
        await EnterAsync();
        try
        {
            await RefreshStateAsync();
            if (State == TransactionState.Ended)
                throw new InvalidOperationException("The transaction was already ended by the database.");

            State = TransactionState.Ended;
            await provider.RollbackTransactionAsync(id);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>The state once a statement that was just cancelled has stopped.</summary>
    public async Task<TransactionState> GetSettledStateAsync()
    {
        if (await _lock.WaitAsync(MaximumWait)) _lock.Release();
        return State;
    }

    private async Task EnterAsync()
    {
        if (!await _lock.WaitAsync(MaximumWait))
            throw new InvalidOperationException("A statement is still running in this transaction. Wait until it is done or cancel it.");
    }

    private async Task RefreshStateAsync()
    {
        if (State == TransactionState.Ended) return;
        try
        {
            State = await provider.GetTransactionStateAsync(id);
        }
        catch
        {
            State = TransactionState.Ended; // the connection is lost
        }
        if (State != TransactionState.Ended) return;

        // Closes the connection, on which statements would take effect at once now
        try { await provider.RollbackTransactionAsync(id); } catch { }
    }
}
