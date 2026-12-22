using DbAnalyser.Analyzers;
using DbAnalyser.Models.Schema;
using DbAnalyser.Models.Usage;
using DbAnalyser.Providers;
using NSubstitute;

namespace DbAnalyser.Tests;

public class UsageAnalyzerTests
{
    [Theory]
    [InlineData(null, UsageLevel.Unused)]
    [InlineData("incomplete", UsageLevel.Unknown)]
    public async Task AnalyzeAsync_CallsNothingUnused_WhenStatisticsAreIncomplete(string? notice, UsageLevel expected)
    {
        var performance = Substitute.For<IPerformanceQueries>();
        performance.GetUsageNoticeAsync(default!, default).ReturnsForAnyArgs(notice);
        performance.GetTableUsageStatsAsync(default!, default).ReturnsForAnyArgs([]);
        performance.GetProcExecutionStatsAsync(default!, default).ReturnsForAnyArgs([]);
        performance.GetFunctionExecutionStatsAsync(default!, default).ReturnsForAnyArgs([]);
        var context = new AnalysisContext
        {
            Provider = Substitute.For<IDbProvider>(),
            CatalogQueries = Substitute.For<ICatalogQueries>(),
            PerformanceQueries = performance,
            ServerQueries = Substitute.For<IServerQueries>(),
            ProviderType = "test"
        };
        var result = new AnalysisResult { Schema = new DatabaseSchema { Tables = [new TableInfo("S", "T", [], [], [])] } };

        await new UsageAnalyzer().AnalyzeAsync(context, result);

        Assert.Equal(expected, Assert.Single(result.UsageAnalysis!.Objects).UsageLevel);
        Assert.Equal(notice, result.UsageAnalysis.Notice);
    }
}
