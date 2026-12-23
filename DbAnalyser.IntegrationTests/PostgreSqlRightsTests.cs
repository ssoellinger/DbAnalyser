using DbAnalyser.Providers.PostgreSql;
using Npgsql;

namespace DbAnalyser.IntegrationTests;

public class PostgreSqlRightsTests
{
    /// <summary>information_schema hides keys from users who may only read, which looked like tables without a primary key.</summary>
    [PostgresFact]
    public async Task AReadOnlyUser_SeesTheKeys()
    {
        var connection = new NpgsqlConnectionStringBuilder(new TestFixture().PostgresConnectionString!);
        var bundle = new PostgreSqlBundle();
        await using var admin = await bundle.Factory.CreateAsync(connection.ConnectionString, CancellationToken.None);
        var name = $"dba_{Guid.NewGuid():N}"[..14];
        var password = Guid.NewGuid().ToString("N");
        try
        {
            await admin.ExecuteQueryAsync($"""
                CREATE ROLE {name} LOGIN PASSWORD '{password}';
                CREATE SCHEMA {name}_s;
                CREATE TABLE {name}_s.parent (a integer, b integer, PRIMARY KEY (a, b));
                CREATE TABLE {name}_s.child (id integer PRIMARY KEY, y integer, x integer,
                    CONSTRAINT fk FOREIGN KEY (x, y) REFERENCES {name}_s.parent (a, b) ON DELETE CASCADE);
                CREATE TABLE {name}_s.other (id integer PRIMARY KEY, x integer, CONSTRAINT fk FOREIGN KEY (x) REFERENCES {name}_s.child (id));
                GRANT USAGE ON SCHEMA {name}_s TO {name};
                GRANT SELECT ON ALL TABLES IN SCHEMA {name}_s TO {name};
                """, CancellationToken.None);

            connection.Username = name;
            connection.Password = password;
            connection.Pooling = false;
            await using var reader = await bundle.Factory.CreateAsync(connection.ConnectionString, CancellationToken.None);

            var keys = (await bundle.CatalogQueries.GetAllColumnsAsync(reader, CancellationToken.None))
                .Where(c => c.Schema == $"{name}_s" && c.IsPrimaryKey).Select(c => $"{c.Table}.{c.Name}");
            Assert.Equal(["child.id", "other.id", "parent.a", "parent.b"], keys);

            // Two constraints may have the same name, and the columns belong together in the order of the key
            var foreignKeys = (await bundle.CatalogQueries.GetAllForeignKeysAsync(reader, CancellationToken.None))
                .Where(f => f.FromSchema == $"{name}_s").Select(f => $"{f.FromTable}.{f.FromColumn}>{f.ToTable}.{f.ToColumn} {f.DeleteRule}");
            Assert.Equal(["child.x>parent.a CASCADE", "child.y>parent.b CASCADE", "other.x>child.id NO ACTION"], foreignKeys);
        }
        finally
        {
            await admin.ExecuteQueryAsync($"DROP SCHEMA IF EXISTS {name}_s CASCADE; DROP ROLE IF EXISTS {name}", CancellationToken.None);
        }
    }
}
