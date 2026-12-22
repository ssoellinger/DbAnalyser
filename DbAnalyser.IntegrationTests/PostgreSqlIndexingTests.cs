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

    [PostgresFact]
    public async Task IndexesOnExpressions_AreListed()
    {
        var bundle = new PostgreSqlBundle();
        await using var provider = await bundle.Factory.CreateAsync(
            new TestFixture().PostgresConnectionString!, CancellationToken.None);
        var table = $"dba_{Guid.NewGuid():N}"[..14];

        await provider.ExecuteQueryAsync($"""
            CREATE TABLE {table} (id integer, "Note" text);
            CREATE INDEX {table}_1 ON {table} (lower("Note"));
            CREATE INDEX {table}_2 ON {table} ("Note", coalesce(id, 0), id);
            """, CancellationToken.None);
        try
        {
            // A comma inside an expression has no space, because ", " separates the columns
            string[] expected = [$"{table}_1: lower(\"Note\")", $"{table}_2: Note, COALESCE(id,0), id"];

            var inventory = await bundle.PerformanceQueries.GetIndexInventoryAsync(provider, CancellationToken.None);
            Assert.Equal(expected, inventory.Where(i => i.TableName == table).Select(i => $"{i.IndexName}: {i.Columns}"));

            var catalog = await bundle.CatalogQueries.GetAllIndexesAsync(provider, CancellationToken.None);
            Assert.Equal(expected, catalog.Where(i => i.TableName == table).Select(i => $"{i.IndexName}: {i.Columns}"));
        }
        finally
        {
            await provider.ExecuteQueryAsync($"DROP TABLE {table}", CancellationToken.None);
        }
    }

    [PostgresFact]
    public async Task MissingIndexes_AreForeignKeysWithoutOne()
    {
        var bundle = new PostgreSqlBundle();
        await using var provider = await bundle.Factory.CreateAsync(
            new TestFixture().PostgresConnectionString!, CancellationToken.None);
        var parent = $"dba_{Guid.NewGuid():N}"[..14];
        var child = $"{parent}_C"; // upper case, so names must be quoted
        Task Execute(string sql) => provider.ExecuteQueryAsync(sql, CancellationToken.None);
        async Task<List<MissingIndexRow>> Missing() =>
            (await bundle.PerformanceQueries.GetMissingIndexesAsync(provider, CancellationToken.None)).Where(m => m.TableName == child).ToList();

        await Execute($"CREATE TABLE {parent} (x integer, y integer, PRIMARY KEY (x, y))");
        try
        {
            await Execute($"""
                CREATE TABLE "{child}" (a integer, b integer, c integer, d integer, "long name" integer, e integer,
                    CONSTRAINT "{child}_ab" FOREIGN KEY (a, b) REFERENCES {parent},
                    CONSTRAINT "{child}_cd" FOREIGN KEY (c, d) REFERENCES {parent},
                    CONSTRAINT "{child}_cd2" FOREIGN KEY (c, d) REFERENCES {parent},
                    CONSTRAINT "{child}_la" FOREIGN KEY ("long name", a) REFERENCES {parent},
                    CONSTRAINT "{child}_ea" FOREIGN KEY (e, a) REFERENCES {parent})
                """);
            // Serves the key in any order, as long as its columns come first
            await Execute($"""CREATE INDEX ON "{child}" (b, a, c)""");
            // These do not: another column is in between, or only some rows are included
            await Execute($"""CREATE INDEX ON "{child}" (c, a, d)""");
            await Execute($"""CREATE INDEX ON "{child}" (e, a) WHERE e > 5""");

            var missing = await Missing();

            Assert.Equal(["c, d", "e, a", "long name, a"], missing.Select(m => m.EqualityColumns!).Order(StringComparer.Ordinal));
            Assert.All(missing, m => Assert.Null(m.ImpactScore)); // not measured
            foreach (var row in missing)
                await Execute(row.CreateStatement!);
            Assert.Empty(await Missing());
        }
        finally
        {
            await Execute($"""DROP TABLE IF EXISTS "{child}", {parent}""");
        }
    }
}
