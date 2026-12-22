using Microsoft.Extensions.Configuration;

namespace DbAnalyser.IntegrationTests;

/// <summary>
/// Shared fixture that loads the connection strings from testsettings.json
/// or the DBANALYSER_CONNECTION_STRING / DBANALYSER_ORACLE_CONNECTION_STRING environment variables.
/// </summary>
public class TestFixture
{
    // Matches the oracle service in docker-compose.yml
    private const string DefaultOracleConnectionString =
        "Data Source=localhost:1521/XEPDB1;User Id=testapp;Password=changeme";

    public string? ConnectionString { get; }
    public string OracleConnectionString { get; }
    public string? PostgresConnectionString { get; }

    public TestFixture()
    {
        var config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("testsettings.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        ConnectionString = config["DBANALYSER_CONNECTION_STRING"]
            ?? config["ConnectionString"];

        OracleConnectionString = config["DBANALYSER_ORACLE_CONNECTION_STRING"]
            ?? config["OracleConnectionString"]
            ?? DefaultOracleConnectionString;

        PostgresConnectionString = config["DBANALYSER_POSTGRES_CONNECTION_STRING"]
            ?? config["PostgresConnectionString"];
    }

    public bool IsAvailable => !string.IsNullOrWhiteSpace(ConnectionString);
}

/// <summary>
/// Marks a test that requires a live SQL Server / Azure SQL connection.
/// Skipped automatically when no connection string is configured.
/// </summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    private static readonly TestFixture Fixture = new();

    public SqlServerFactAttribute()
    {
        if (!Fixture.IsAvailable)
            Skip = "No SQL Server connection string configured. Set ConnectionString in testsettings.json or DBANALYSER_CONNECTION_STRING env var.";
    }
}
