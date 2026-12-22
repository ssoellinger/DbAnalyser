using DbAnalyser.Analyzers;
using DbAnalyser.Models.Schema;
using DbAnalyser.Models.Usage;
using DbAnalyser.Providers;
using NSubstitute;

namespace DbAnalyser.Tests;

public class UsageAnalyzerTests
{
    [Theory]
    [InlineData(null, true, UsageLevel.Unused)]
    [InlineData("incomplete", true, UsageLevel.Unknown)]
    // Not being referenced in the database says nothing about the application
    [InlineData(null, false, UsageLevel.Unknown)]
    public async Task AnalyzeAsync_CallsNothingUnused_ThatWasNotMeasured(string? notice, bool isMeasured, UsageLevel expected)
    {
        var performance = Substitute.For<IPerformanceQueries>();
        performance.GetUsageNoticeAsync(default!, default).ReturnsForAnyArgs(notice);
        performance.GetTableUsageStatsAsync(default!, default).ReturnsForAnyArgs(
            isMeasured ? [new TableUsageRow("S", "T", 0, 0, null, null, null)] : []);
        performance.GetProcExecutionStatsAsync(default!, default).ReturnsForAnyArgs([]);
        performance.GetFunctionExecutionStatsAsync(default!, default).ReturnsForAnyArgs([]);
        var server = Substitute.For<IServerQueries>();
        server.GetServerUptimeAsync(default!, default).ReturnsForAnyArgs((DateTime.UtcNow.AddDays(-60), 60));
        var catalog = Substitute.For<ICatalogQueries>();
        catalog.GetRowCountsAsync(default!, default).ReturnsForAnyArgs([]);
        var context = new AnalysisContext
        {
            Provider = Substitute.For<IDbProvider>(),
            CatalogQueries = catalog,
            PerformanceQueries = performance,
            ServerQueries = server,
            ProviderType = "test"
        };
        var result = new AnalysisResult { Schema = new DatabaseSchema { Tables = [new TableInfo("S", "T", [], [], [])] } };

        await new UsageAnalyzer().AnalyzeAsync(context, result);

        Assert.Equal(expected, Assert.Single(result.UsageAnalysis!.Objects).UsageLevel);
        Assert.Equal(notice, result.UsageAnalysis.Notice);
    }

    [Fact]
    public async Task AnalyzeAsync_SaysWhenStatisticsFail_AndStopsWhenCancelled()
    {
        var performance = Substitute.For<IPerformanceQueries>();
        Exception error = new TimeoutException();
        performance.GetTableUsageStatsAsync(default!, default).ReturnsForAnyArgs<List<TableUsageRow>>(_ => throw error);
        var catalog = Substitute.For<ICatalogQueries>();
        catalog.GetRowCountsAsync(default!, default).ReturnsForAnyArgs([]);
        var context = new AnalysisContext
        {
            Provider = Substitute.For<IDbProvider>(),
            CatalogQueries = catalog,
            PerformanceQueries = performance,
            ServerQueries = Substitute.For<IServerQueries>(),
            ProviderType = "test"
        };
        performance.GetUsageNoticeAsync(default!, default).ReturnsForAnyArgs((string?)null);
        var result = new AnalysisResult { Schema = new DatabaseSchema() };

        await new UsageAnalyzer().AnalyzeAsync(context, result);
        Assert.Contains("DMV Table Reads", result.UsageAnalysis!.Notice);

        error = new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => new UsageAnalyzer().AnalyzeAsync(context, result));
    }
}
