using DbAnalyser.Providers;
using DbAnalyser.Providers.PostgreSql;
using DbAnalyser.Providers.SqlServer;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DbAnalyser.Tests;

public class IndexInventoryErrorTests
{
    [Theory]
    [InlineData(typeof(PostgreSqlPerformanceQueries))]
    [InlineData(typeof(SqlServerPerformanceQueries))]
    public async Task FailedQuery_IsReported_InsteadOfLookingLikeNoIndexes(Type queries)
    {
        var provider = Substitute.For<IDbProvider>();
        provider.ExecuteQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("connection lost"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ((IPerformanceQueries)Activator.CreateInstance(queries)!).GetIndexInventoryAsync(provider, CancellationToken.None));

        Assert.Equal("connection lost", error.Message);
    }

    [Fact]
    public async Task SqlServer_DoesNotStartAnotherQuery_AfterCancelling()
    {
        var provider = Substitute.For<IDbProvider>();
        provider.ExecuteQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new SqlServerPerformanceQueries().GetIndexInventoryAsync(provider, CancellationToken.None));

        await provider.Received(1).ExecuteQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
