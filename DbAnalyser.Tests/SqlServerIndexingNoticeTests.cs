using System.Data;
using DbAnalyser.Providers;
using DbAnalyser.Providers.SqlServer;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DbAnalyser.Tests;

public class SqlServerIndexingNoticeTests
{
    private readonly IDbProvider _provider = Substitute.For<IDbProvider>();
    private readonly IPerformanceQueries _queries = new SqlServerPerformanceQueries();

    [Fact]
    public async Task WithoutAccess_TheReasonIsGiven()
    {
        _provider.ExecuteQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("VIEW SERVER STATE permission was denied"));

        var notice = await _queries.GetIndexingNoticeAsync(_provider, CancellationToken.None);

        Assert.Contains("missing-index suggestions", notice);
        Assert.Contains("VIEW SERVER STATE permission was denied", notice);
        Assert.Contains("VIEW SERVER STATE permission was denied", await _queries.GetUsageNoticeAsync(_provider, CancellationToken.None));
    }

    [Fact]
    public async Task WithAccess_ThereIsNoNotice()
    {
        _provider.ExecuteQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new DataTable());

        Assert.Null(await _queries.GetIndexingNoticeAsync(_provider, CancellationToken.None));
        Assert.Null(await _queries.GetUsageNoticeAsync(_provider, CancellationToken.None));
    }
}
