using DbAnalyser.Providers;
using DbAnalyser.Providers.PostgreSql;

namespace DbAnalyser.IntegrationTests;

public class PostgreSqlIndexingTests
{
    [PostgresFact]
    public async Task IndexInventory_LeavesOutWhatPostgreSqlDoesNotCount()
    {
        var bundle = new PostgreSqlBundle();
        await using var provider = await bundle.Factory.CreateAsync(
            new TestFixture().PostgresConnectionString!, CancellationToken.None);
        var table = $"dba_{Guid.NewGuid():N}"[..14];

        await provider.ExecuteQueryAsync($"CREATE TABLE {table} (id integer PRIMARY KEY, note text)", CancellationToken.None);
        try
        {
            var inventory = await bundle.PerformanceQueries.GetIndexInventoryAsync(provider, CancellationToken.None);

            // Every table with long texts has an internal one in a schema of PostgreSQL
            Assert.DoesNotContain(inventory, i => i.SchemaName.StartsWith("pg_"));
            var index = Assert.Single(inventory, i => i.TableName == table);
            Assert.Equal(0, index.UserScans); // counted, and not used yet
            Assert.Equal((null, null, null), (index.UserSeeks, index.UserLookups, index.UserUpdates));
        }
        finally
        {
            await provider.ExecuteQueryAsync($"DROP TABLE {table}", CancellationToken.None);
        }
    }
}
