using DbAnalyser.Api.Services;
using Microsoft.AspNetCore.Http;

namespace DbAnalyser.Tests;

public class ApiTokenTests
{
    [Theory]
    [InlineData("/api/query/1", "Bearer secret", "", true)]
    [InlineData("/api/query/1", "", "", false)]
    [InlineData("/api/query/1", "Bearer ", "", false)]
    [InlineData("/api/query/1", "Bearer other", "", false)]
    [InlineData("/api/query/1", "secret", "", false)]
    [InlineData("/api/query/1", "", "?access_token=secret", false)] // addresses end up in logs
    [InlineData("/hubs/analysis", "", "?access_token=secret", true)]
    [InlineData("/hubs/analysis", "", "?access_token=other", false)]
    [InlineData("/api/health", "", "", true)]
    [InlineData("/api/health/x", "", "", false)]
    public void OnlyTheRightTokenIsAllowed(string path, string authorization, string query, bool expected)
    {
        var request = new DefaultHttpContext().Request;
        request.Path = path;
        request.QueryString = new QueryString(query);
        request.Headers.Authorization = authorization;

        Assert.Equal(expected, new ApiToken("secret").Allows(request));
    }
}
