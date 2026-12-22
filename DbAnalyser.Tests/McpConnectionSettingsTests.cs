using DbAnalyser.Mcp;
using DbAnalyser.Providers;
using DbAnalyser.Providers.Oracle;
using DbAnalyser.Providers.PostgreSql;
using DbAnalyser.Providers.SqlServer;

namespace DbAnalyser.Tests;

public class McpConnectionSettingsTests
{
    private static readonly ProviderRegistry Registry = new([new SqlServerBundle(), new PostgreSqlBundle(), new OracleBundle()]);

    private static ConnectionSettings Read(string? provider, string? connectionString) => ConnectionSettings.Read(
        name => name == ConnectionSettings.ProviderVariable ? provider : connectionString, Registry);

    [Fact]
    public void Read_AcceptsEachProvider()
    {
        Assert.Equal("postgresql", Read("PostgreSQL", "Host=x;Database=y").Bundle.ProviderType);
        Assert.Equal("oracle", Read("oracle", "Data Source=x;User Id=y").Bundle.ProviderType);
        Assert.Equal("sqlserver", Read("sqlserver", "Server=x;Database=y").Bundle.ProviderType);
    }

    [Theory]
    [InlineData(null, "Server=x")]
    [InlineData("mysql", "Server=x")]
    [InlineData("sqlserver", " ")]
    public void Read_SaysWhichVariableIsWrong(string? provider, string connectionString) =>
        Assert.Contains("DBANALYSER_MCP_", Assert.Throws<ArgumentException>(() => Read(provider, connectionString)).Message);

    [Theory]
    [InlineData("sqlserver")]
    [InlineData("postgresql")]
    [InlineData("oracle")]
    public void Read_NeverRepeatsThePassword(string provider)
    {
        // An unquoted semicolon makes the rest of the password look like a setting
        var error = Assert.Throws<ArgumentException>(() => Read(provider, "Password=top;s3cret=1;nonsense"));
        Assert.DoesNotContain("s3cret", error.ToString());
        Assert.DoesNotContain("top", Read("postgresql", "Host=x;Password=top").ToString());
    }
}
