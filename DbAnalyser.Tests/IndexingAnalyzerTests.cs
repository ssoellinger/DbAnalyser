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
}
