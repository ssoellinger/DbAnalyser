namespace DbAnalyser.Providers;

/// <summary>How much of a column can be profiled, depending on what its type supports.</summary>
public enum ColumnProfileLevel
{
    NullCount,
    DistinctCount,
    MinMax
}

/// <summary>Schema metadata extraction — provider-specific SQL lives behind this interface.</summary>
public interface ICatalogQueries
{
    // Schema
    Task<List<ColumnRow>> GetAllColumnsAsync(IDbProvider provider, CancellationToken ct);
    Task<List<IndexRow>> GetAllIndexesAsync(IDbProvider provider, CancellationToken ct);
    Task<List<ForeignKeyRow>> GetAllForeignKeysAsync(IDbProvider provider, CancellationToken ct);
    Task<List<ViewRow>> GetAllViewsAsync(IDbProvider provider, CancellationToken ct);
    Task<List<StoredProcRow>> GetStoredProceduresAsync(IDbProvider provider, CancellationToken ct);
    Task<List<FunctionRow>> GetFunctionsAsync(IDbProvider provider, CancellationToken ct);
    Task<List<TriggerRow>> GetTriggersAsync(IDbProvider provider, CancellationToken ct);
    Task<List<SynonymRow>> GetSynonymsAsync(IDbProvider provider, CancellationToken ct);
    Task<List<SequenceRow>> GetSequencesAsync(IDbProvider provider, CancellationToken ct);
    Task<List<UdtRow>> GetUserDefinedTypesAsync(IDbProvider provider, CancellationToken ct);
    Task<List<JobRow>> GetJobsAsync(IDbProvider provider, string databaseName, CancellationToken ct);

    // Relationships
    Task<List<ObjectDependencyRow>> GetObjectDependenciesAsync(IDbProvider provider, CancellationToken ct);

    /// <summary>
    /// Rows per table as the database remembers them, without reading the tables. They may be outdated,
    /// and tables whose number is not known are missing.
    /// </summary>
    Task<List<RowCountRow>> GetRowCountsAsync(IDbProvider provider, CancellationToken ct);

    // Profiling
    /// <summary>What can be measured for a column of this type, as named by <see cref="GetAllColumnsAsync"/>.</summary>
    ColumnProfileLevel GetProfileLevel(string dataType);
    string BuildCountSql(string schema, string table);
    string BuildColumnProfileSql(string schema, string table, string column, bool canMinMax, string? dataType = null);
    string BuildNullCountSql(string schema, string table, string column);
}
