using DbAnalyser.Analyzers;
using DbAnalyser.Models.Schema;
using DbAnalyser.Providers;
using NSubstitute;

namespace DbAnalyser.Tests;

public class IndexingAnalyzerTests
{
    [Theory]
    [InlineData(false, "A", false, "A,B", "First")]
    [InlineData(true, "A", false, "A,B", null)]   // the unique index enforces its key
    [InlineData(true, "A", false, "A", "Second")]
    [InlineData(false, "A", true, "A", "First")]
    [InlineData(false, "A", false, "B", null)]
    public async Task AnalyzeAsync_SuggestsOnlyRedundantIndexes(
        bool firstUnique, string firstColumns, bool secondUnique, string secondColumns, string? expected)
    {
        var performance = Substitute.For<IPerformanceQueries>();
        performance.GetIndexInventoryAsync(default!, default).ReturnsForAnyArgs([]);
        performance.GetMissingIndexesAsync(default!, default).ReturnsForAnyArgs([]);
        var context = new AnalysisContext
        {
            Provider = Substitute.For<IDbProvider>(),
            CatalogQueries = Substitute.For<ICatalogQueries>(),
            PerformanceQueries = performance,
            ServerQueries = Substitute.For<IServerQueries>(),
            ProviderType = "test"
        };
        var table = new TableInfo("S", "T", [],
        [
            new IndexInfo("First", "NORMAL", firstUnique, false, [.. firstColumns.Split(',')]),
            new IndexInfo("Second", "NORMAL", secondUnique, false, [.. secondColumns.Split(',')])
        ], []);
        var result = new AnalysisResult { Schema = new DatabaseSchema { Tables = [table] } };

        await new IndexingAnalyzer().AnalyzeAsync(context, result);

        Assert.Equal(expected, result.IndexRecommendations!.SingleOrDefault()?.IndexName);
    }

    [Theory]
    [InlineData("sqlserver", 60, "DROP INDEX [I] ON [S].[T]")]
    [InlineData("sqlserver", 3, "Use is only counted for 3 days")]
    [InlineData("postgresql", 3, "DROP INDEX \"S\".\"I\"")]
    public async Task AnalyzeAsync_SuggestsDroppingUnusedIndexes_OnlyAfterAWhile(string provider, int days, string expected)
    {
        var performance = Substitute.For<IPerformanceQueries>();
        performance.GetIndexInventoryAsync(default!, default).ReturnsForAnyArgs(
            [new Models.Indexing.IndexInventoryItem("S", "T", "I", "NONCLUSTERED", false, false, "A", 0, 0, 0, 5, 8)]);
        performance.GetMissingIndexesAsync(default!, default).ReturnsForAnyArgs([]);
        var server = Substitute.For<IServerQueries>();
        server.GetServerUptimeAsync(default!, default).ReturnsForAnyArgs((DateTime.UtcNow.AddDays(-days), days));
        // An index on some of the rows does not replace one on all of them
        var table = new TableInfo("S", "T", [], [
            new IndexInfo("I", "NONCLUSTERED", false, false, ["A"]),
            new IndexInfo("Filtered", "NONCLUSTERED", false, false, ["A", "B"], Filter: "([B]>(0))")], []);
        var result = new AnalysisResult { Schema = new DatabaseSchema { Tables = [table] } };

        await new IndexingAnalyzer().AnalyzeAsync(new AnalysisContext
        {
            Provider = Substitute.For<IDbProvider>(),
            CatalogQueries = Substitute.For<ICatalogQueries>(),
            PerformanceQueries = performance,
            ServerQueries = server,
            ProviderType = provider
        }, result);

        Assert.StartsWith(expected, Assert.Single(result.IndexRecommendations!).Recommendation);
    }
}
