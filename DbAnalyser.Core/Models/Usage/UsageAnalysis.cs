namespace DbAnalyser.Models.Usage;

public class UsageAnalysis
{
    public DateTime? ServerStartTime { get; set; }
    public int? ServerUptimeDays { get; set; }
    /// <summary>Set when the statistics are incomplete, so nothing can be called unused.</summary>
    public string? Notice { get; set; }
    public List<ObjectUsage> Objects { get; set; } = [];
}
