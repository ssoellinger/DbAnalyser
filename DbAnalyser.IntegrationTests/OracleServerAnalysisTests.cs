using System.Data;
using DbAnalyser.Analyzers;
using DbAnalyser.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.IntegrationTests;

public class OracleServerAnalysisTests : IAsyncLifetime
{
    private readonly string _connectionString = new TestFixture().OracleConnectionString;
    private readonly string _prefix = $"DBA_{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    private string Parent => $"{_prefix}_P";
    private string Child => $"{_prefix}_C";
    private string Trigger => $"{_prefix}_T";
    private string Owner => new OracleConnectionStringBuilder(_connectionString).UserID.ToUpperInvariant();

    // Skipped tests are never constructed, so this only runs when Oracle is reachable.
    public async Task InitializeAsync()
    {
        await ExecuteAsync($"CREATE TABLE {Parent} (ID NUMBER PRIMARY KEY)");
        await ExecuteAsync($"CREATE TABLE {Child} (ID NUMBER PRIMARY KEY, PARENT_ID NUMBER REFERENCES {Parent}(ID))");
        await ExecuteAsync($"CREATE TRIGGER {Trigger} BEFORE INSERT ON {Child} FOR EACH ROW BEGIN NULL; END;");
    }

    public async Task DisposeAsync()
    {
        foreach (var table in new[] { Child, Parent })
        {
            try { await ExecuteAsync($"DROP TABLE {table} CASCADE CONSTRAINTS PURGE"); }
            catch (OracleException ex) when (ex.Number == 942) { }
        }
    }

    [OracleFact]
    public async Task RunAsync_ReportsEachObjectOnce_UnderItsOwnSchema()
    {
        var orchestrator = new ServerAnalysisOrchestrator([new SchemaAnalyzer(), new RelationshipAnalyzer()], new OracleBundle());

        var result = await orchestrator.RunAsync(_connectionString, ["schema", "relationships"]);

        Assert.Empty(result.FailedDatabases);
        Assert.Single(result.Schema!.Tables, t => t.TableName == Parent);
        Assert.All(result.Schema.Tables, t => Assert.Equal(t.SchemaName, t.DatabaseName));
        Assert.All(result.Schema.Synonyms, s => Assert.Equal(s.SchemaName, s.DatabaseName));
        Assert.All(result.Schema.Sequences, s => Assert.Equal(s.SchemaName, s.DatabaseName));

        var dependencies = result.Relationships!.Dependencies;
        var parent = Assert.Single(dependencies, d => d.TableName == Parent);
        var child = Assert.Single(dependencies, d => d.TableName == Child);
        var trigger = Assert.Single(dependencies, d => d.TableName == Trigger);

        Assert.Equal([$"{Owner}.{Owner}.{Child}"], parent.ReferencedBy);
        Assert.Equal([parent.FullName], child.DependsOn);
        Assert.Equal([child.FullName], trigger.DependsOn);
        Assert.DoesNotContain(result.Relationships.ViewDependencies, d => d.ToSchema is "SYS" or "PUBLIC");
    }

    [OracleFact]
    public async Task EnumerateDatabases_LeavesOutSchemasOfOracle()
    {
        var bundle = new OracleBundle();
        await using var provider = await bundle.Factory.CreateAsync(_connectionString, CancellationToken.None);
        var ofOracle = (await provider.ExecuteQueryAsync("SELECT USERNAME FROM ALL_USERS WHERE ORACLE_MAINTAINED = 'Y'"))
            .Rows.Cast<DataRow>().Select(r => r[0].ToString()!);

        var schemas = await bundle.ServerQueries.EnumerateDatabasesAsync(provider, CancellationToken.None);

        Assert.Contains(Owner, schemas);
        Assert.Empty(schemas.Intersect(ofOracle));
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var conn = new OracleConnection(OracleTestBase.WithOwnPool(_connectionString));
        await conn.OpenAsync();
        await using var cmd = new OracleCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
