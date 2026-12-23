using DbAnalyser.Models.Usage;
using DbAnalyser.Providers;

namespace DbAnalyser.Analyzers.Signals;

public class DmvTableReadsSignal : IUsageSignal
{
    public string Name => "DMV Table Reads";

    public async Task<List<SignalResult>> EvaluateAsync(AnalysisContext context, AnalysisResult result, CancellationToken ct)
    {
        var results = new List<SignalResult>();
        var uptimeDays = result.UsageAnalysis?.ServerUptimeDays ?? 0;

        var rows = await context.PerformanceQueries.GetTableUsageStatsAsync(context.Provider, ct);

        // Profiling reads a table completely for each column, sometimes more than once, and the database counts that too
        var ownReads = (result.Schema?.Tables ?? []).DistinctBy(t => $"{t.SchemaName}.{t.TableName}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(t => $"{t.SchemaName}.{t.TableName}", t => 5 * (t.Columns.Count + 1), StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var objectName = $"{row.SchemaName}.{row.TableName}";

            if (row.Evidence is not null)
            {
                results.Add(new SignalResult(objectName, row.ObjectType, 1.0, row.Evidence));
            }
            else if (row.TotalReads > 0 && row.TotalReads <= ownReads.GetValueOrDefault(objectName))
            {
                results.Add(new SignalResult(objectName, "Table", 0,
                    $"Table has only {row.TotalReads:N0} reads since server start, which may come from an analysis like this one"));
            }
            else if (row.TotalReads > 0)
            {
                results.Add(new SignalResult(objectName, "Table", 1.0,
                    $"Table has {row.TotalReads:N0} reads and {row.TotalWrites:N0} writes since server start"));
            }
            else if (row.TotalReads == 0 && row.TotalWrites == 0 && uptimeDays >= 30)
            {
                results.Add(new SignalResult(objectName, "Table", -0.8,
                    $"No reads or writes detected in {uptimeDays} days of uptime", IsMeasured: true));
            }
        }

        return results;
    }
}
