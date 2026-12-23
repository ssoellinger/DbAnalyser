using DbAnalyser.Analyzers.Signals;
using DbAnalyser.Models.Usage;
using DbAnalyser.Providers;

namespace DbAnalyser.Analyzers;

public class UsageAnalyzer : IAnalyzer
{
    public string Name => "usage";

    private readonly List<IUsageSignal> _signals =
    [
        new DmvTableReadsSignal(),
        new DmvProcExecutionSignal(),
        new QueryStoreSignal(),
        new RowCountSignal(),
        new DependencyOrphanSignal(),
        new NamingPatternSignal(),
    ];

    public async Task AnalyzeAsync(AnalysisContext context, AnalysisResult result, CancellationToken ct = default)
    {
        var analysis = new UsageAnalysis();

        // Query server uptime
        var (startTime, uptimeDays) = await context.ServerQueries.GetServerUptimeAsync(context.Provider, ct);
        analysis.ServerStartTime = startTime;
        analysis.ServerUptimeDays = uptimeDays;

        analysis.Notice = await context.PerformanceQueries.GetUsageNoticeAsync(context.Provider, ct);

        // Attach early so signals can read uptime
        result.UsageAnalysis = analysis;

        // Run all signals and collect results
        var allSignals = new List<SignalResult>();

        foreach (var signal in _signals)
        {
            try
            {
                var signalResults = await signal.EvaluateAsync(context, result, ct);
                allSignals.AddRange(signalResults);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && !ct.IsCancellationRequested)
            {
                // One missing signal doesn't break the analysis, but without it nothing can be called unused
                analysis.Notice ??= $"Some usage statistics could not be read ({signal.Name}), so usage is only estimated.";
            }
        }

        // Group by object and compute scores
        var grouped = allSignals.GroupBy(s => $"{s.ObjectName}|{s.ObjectType}", StringComparer.OrdinalIgnoreCase);

        foreach (var group in grouped)
        {
            var signals = group.ToList();
            var first = signals[0];
            // A counted use is proof, so hints such as a name cannot outweigh it
            var proof = signals.Max(s => s.Weight);
            var hints = signals.Where(s => s.Weight != 0).ToList();
            var score = proof >= ProvenUse ? proof : hints.Count > 0 ? hints.Average(s => s.Weight) : 0;

            var usage = new ObjectUsage
            {
                ObjectName = first.ObjectName,
                ObjectType = first.ObjectType,
                Score = Math.Round(score, 3),
                UsageLevel = hints.Count == 0 ? UsageLevel.Unknown : MapScoreToLevel(score, canProveUnused: analysis.Notice is null && signals.Any(s => s.IsMeasured)),
                Evidence = signals.Select(s => s.Evidence).ToList(),
            };

            analysis.Objects.Add(usage);
        }

        // Sort: Unused first, then Low, then Unknown, then Active
        analysis.Objects.Sort((a, b) =>
        {
            var order = LevelOrder(a.UsageLevel).CompareTo(LevelOrder(b.UsageLevel));
            return order != 0 ? order : a.Score.CompareTo(b.Score);
        });
    }

    private const double ProvenUse = 0.8;

    private static UsageLevel MapScoreToLevel(double score, bool canProveUnused)
    {
        return score switch
        {
            >= 0.3 => UsageLevel.Active,
            >= -0.3 => UsageLevel.Low,
            _ => canProveUnused ? UsageLevel.Unused : UsageLevel.Unknown,
        };
    }

    private static int LevelOrder(UsageLevel level) => level switch
    {
        UsageLevel.Unused => 0,
        UsageLevel.Low => 1,
        UsageLevel.Unknown => 2,
        UsageLevel.Active => 3,
        _ => 4,
    };
}
