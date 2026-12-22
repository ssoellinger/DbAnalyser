namespace DbAnalyser.IntegrationTests;

/// <summary>
/// Marks a test that creates its own tables on a PostgreSQL server.
/// Runs only when a server is configured explicitly.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(new TestFixture().PostgresConnectionString))
            Skip = "No PostgreSQL test server configured. Set PostgresConnectionString in testsettings.json or the DBANALYSER_POSTGRES_CONNECTION_STRING env var.";
    }
}
