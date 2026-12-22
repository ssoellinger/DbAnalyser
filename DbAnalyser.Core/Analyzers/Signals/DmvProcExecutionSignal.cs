using DbAnalyser.Models.Usage;
using DbAnalyser.Providers;

namespace DbAnalyser.Analyzers.Signals;

public class DmvProcExecutionSignal : IUsageSignal
{
    public string Name => "DMV Proc Execution";

    public async Task<List<SignalResult>> EvaluateAsync(AnalysisContext context, AnalysisResult result, CancellationToken ct)
    {
        var results = new List<SignalResult>();
        var uptimeDays = result.UsageAnalysis?.ServerUptimeDays ?? 0;

        // The server forgets a procedure or function when it needs the memory, so a missing count does not prove
        // that it was never executed
        const string noExecution = "No execution remembered. The server forgets those that run rarely";

        // Stored procedures
        var procRows = await context.PerformanceQueries.GetProcExecutionStatsAsync(context.Provider, ct);

        foreach (var row in procRows)
        {
            var objectName = $"{row.SchemaName}.{row.ProcName}";

            if (row.ExecutionCount > 0)
            {
                var lastExecStr = row.LastExecution is { } last ? $", last at {last:yyyy-MM-dd HH:mm}" : "";
                results.Add(new SignalResult(objectName, "Procedure", 1.0,
                    $"Executed {row.ExecutionCount:N0} times{lastExecStr}"));
            }
            else if (uptimeDays >= 30)
            {
                results.Add(new SignalResult(objectName, "Procedure", -0.8,
                    noExecution));
            }
        }

        // Functions
        try
        {
            var funcRows = await context.PerformanceQueries.GetFunctionExecutionStatsAsync(context.Provider, ct);

            foreach (var row in funcRows)
            {
                var objectName = $"{row.SchemaName}.{row.FuncName}";

                if (row.ExecutionCount > 0)
                {
                    var lastExecStr = row.LastExecution is { } last ? $", last at {last:yyyy-MM-dd HH:mm}" : "";
                    results.Add(new SignalResult(objectName, "Function", 1.0,
                        $"Executed {row.ExecutionCount:N0} times{lastExecStr}"));
                }
                else if (uptimeDays >= 30)
                {
                    results.Add(new SignalResult(objectName, "Function", -0.8,
                        noExecution));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Function stats not available on older SQL Server versions
        }

        return results;
    }
}
