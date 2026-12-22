using DbAnalyser.Analyzers;
using DbAnalyser.Providers;
using DbAnalyser.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.IntegrationTests;

/// <summary>
/// Gives each Oracle test its own object names and removes everything that starts with them afterwards.
/// Skipped tests are never constructed, so this only runs when Oracle is reachable.
/// </summary>
public abstract class OracleTestBase : IAsyncLifetime
{
    protected readonly string ConnectionString = new TestFixture().OracleConnectionString;
    protected readonly string Prefix = $"DBA_{Guid.NewGuid():N}"[..14].ToUpperInvariant();
    protected readonly OracleBundle Bundle = new();

    protected string Owner => new OracleConnectionStringBuilder(ConnectionString).UserID.ToUpperInvariant();

    public abstract Task InitializeAsync();

    public virtual Task DisposeAsync() => DropAllAsync(ConnectionString, Prefix);

    /// <summary>
    /// Drops everything whose name starts with the prefix. Oracle can report a table as missing while tests that
    /// run at the same time drop others, so this looks again at what is left instead of trusting the error.
    /// </summary>
    internal static Task DropAllAsync(string connectionString, string prefix) => ExecuteAsync(connectionString, $"""
        DECLARE
            remaining NUMBER;
        BEGIN
            FOR attempt IN 1..5 LOOP
                FOR j IN (SELECT job_name FROM user_scheduler_jobs WHERE job_name LIKE '{prefix}%') LOOP
                    DBMS_SCHEDULER.DROP_JOB(j.job_name, force => TRUE);
                END LOOP;
                FOR o IN (SELECT object_type, object_name FROM user_objects
                          WHERE object_name LIKE '{prefix}%'
                            AND object_type IN ('MATERIALIZED VIEW', 'VIEW', 'TABLE', 'PACKAGE', 'PROCEDURE', 'FUNCTION', 'TYPE', 'SEQUENCE')
                          ORDER BY DECODE(object_type, 'MATERIALIZED VIEW', 0, 'TABLE', 1, 2)) LOOP
                    BEGIN
                        EXECUTE IMMEDIATE 'DROP ' || o.object_type || ' ' || o.object_name ||
                            CASE o.object_type WHEN 'TABLE' THEN ' CASCADE CONSTRAINTS PURGE' WHEN 'TYPE' THEN ' FORCE' END;
                    EXCEPTION WHEN OTHERS THEN
                        -- already gone together with its parent object
                        IF SQLCODE NOT IN (-942, -4043, -12003, -12083) THEN RAISE; END IF;
                    END;
                END LOOP;
                SELECT COUNT(*) INTO remaining FROM user_objects WHERE object_name LIKE '{prefix}%';
                EXIT WHEN remaining = 0;
            END LOOP;
            IF remaining > 0 THEN RAISE_APPLICATION_ERROR(-20000, 'Test objects were left behind: {prefix}'); END IF;
        END;
        """);

    protected async Task<AnalysisResult> AnalyzeAsync(params IAnalyzer[] analyzers)
    {
        await using var provider = await Bundle.Factory.CreateAsync(
            Bundle.Factory.SetDatabase(ConnectionString, Owner), CancellationToken.None);
        var context = new AnalysisContext
        {
            Provider = provider,
            CatalogQueries = Bundle.CatalogQueries,
            PerformanceQueries = Bundle.PerformanceQueries,
            ServerQueries = Bundle.ServerQueries,
            ProviderType = Bundle.ProviderType
        };
        var result = new AnalysisResult();
        foreach (var analyzer in analyzers)
            await analyzer.AnalyzeAsync(context, result);
        return result;
    }

    /// <summary>A pool of its own for test setup, so that the schema chosen by tested queries doesn't carry over.</summary>
    internal static string WithOwnPool(string connectionString) =>
        new OracleConnectionStringBuilder(connectionString) { ConnectionTimeout = 20 }.ConnectionString;

    protected Task ExecuteAsync(string sql) => ExecuteAsync(ConnectionString, sql);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var conn = new OracleConnection(WithOwnPool(connectionString));
        await conn.OpenAsync();
        await using var cmd = new OracleCommand(sql.ReplaceLineEndings("\n"), conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
