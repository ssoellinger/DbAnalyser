namespace DbAnalyser.Models.Profiling;

public class TableProfile
{
    public string SchemaName { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string? DatabaseName { get; set; }
    public long RowCount { get; set; }
    /// <summary>The table is so large that reading all of it would slow the database down for others. The row count is an estimate then.</summary>
    public bool IsTooLarge { get; set; }
    public List<ColumnProfile> ColumnProfiles { get; set; } = [];
    public string FullName => DatabaseName is not null
        ? $"{DatabaseName}.{SchemaName}.{TableName}"
        : $"{SchemaName}.{TableName}";
}
