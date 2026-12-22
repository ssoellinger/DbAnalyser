namespace DbAnalyser.Models.Indexing;

public record IndexInventoryItem(
    string SchemaName,
    string TableName,
    string IndexName,
    string IndexType,
    bool IsUnique,
    bool IsClustered,
    string Columns,
    // Null when the database does not count this or the user may not read it
    long? UserSeeks,
    long? UserScans,
    long? UserLookups,
    long? UserUpdates,
    long SizeKB)
{
    public string? DatabaseName { get; init; }
}
