using DbAnalyser.Models.Usage;
using DbAnalyser.Providers;

namespace DbAnalyser.Analyzers.Signals;

public class RowCountSignal : IUsageSignal
{
    public string Name => "Row Count";

    public async Task<List<SignalResult>> EvaluateAsync(AnalysisContext context, AnalysisResult result, CancellationToken ct)
    {
        // Counting here would read every table, and the database would count that as use
        var counts = result.Profiles?.Select(p => (Name: p.FullName, p.RowCount))
            ?? (await context.CatalogQueries.GetRowCountsAsync(context.Provider, ct))
                .Select(r => (Name: $"{r.SchemaName}.{r.TableName}", r.RowCount));

        return counts.Select(c => c.RowCount == 0
            ? new SignalResult(c.Name, "Table", -0.3, "Table has 0 rows")
            : new SignalResult(c.Name, "Table", 0, // having rows says nothing about use
                $"Table has {c.RowCount:N0} rows")).ToList();
    }
}
