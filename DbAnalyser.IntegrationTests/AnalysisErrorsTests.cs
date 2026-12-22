using System.Data.Common;
using DbAnalyser.Api.Endpoints;

namespace DbAnalyser.IntegrationTests;

public class AnalysisErrorsTests
{
    private sealed class DatabaseException(string message) : DbException(message);

    [Fact]
    public void Describe_GivesTheReasonOfTheDatabase() =>
        Assert.Equal("Analysis failed: permission denied for table t", AnalysisErrors.Describe(new DatabaseException("permission denied for table t")));

    [Fact]
    public void Describe_DoesNotShowInternalErrors() =>
        Assert.Equal("Analysis failed. Please try again.", AnalysisErrors.Describe(new NullReferenceException("internal")));
}
