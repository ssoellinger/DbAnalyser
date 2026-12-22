using DbAnalyser.Models.Indexing;

namespace DbAnalyser.Providers;

/// <summary>DMV / usage metrics — provider-specific SQL lives behind this interface.</summary>
public interface IPerformanceQueries
{
    // Indexing
    Task<List<IndexInventoryItem>> GetIndexInventoryAsync(IDbProvider provider, CancellationToken ct);
    Task<List<MissingIndexRow>> GetMissingIndexesAsync(IDbProvider provider, CancellationToken ct);
    /// <summary>Says why index usage or suggestions are missing, or null if they could be read.</summary>
    Task<string?> GetIndexingNoticeAsync(IDbProvider provider, CancellationToken ct) => Task.FromResult<string?>(null);

    // Usage signals
    /// <summary>
    /// Says why missing usage does not prove that an object is unused, or null if the statistics are complete.
    /// </summary>
    Task<string?> GetUsageNoticeAsync(IDbProvider provider, CancellationToken ct) => Task.FromResult<string?>(null);
    Task<List<TableUsageRow>> GetTableUsageStatsAsync(IDbProvider provider, CancellationToken ct);
    Task<List<ProcUsageRow>> GetProcExecutionStatsAsync(IDbProvider provider, CancellationToken ct);
    Task<List<FuncUsageRow>> GetFunctionExecutionStatsAsync(IDbProvider provider, CancellationToken ct);
    Task<bool> IsQueryStoreEnabledAsync(IDbProvider provider, CancellationToken ct);
    Task<List<QsProcRow>> GetQueryStoreProcStatsAsync(IDbProvider provider, CancellationToken ct);
    Task<List<QsTextRow>> GetQueryStoreTopQueriesAsync(IDbProvider provider, int topN, CancellationToken ct);
}
