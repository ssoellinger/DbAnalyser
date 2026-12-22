using DbAnalyser.Providers.PostgreSql;

namespace DbAnalyser.IntegrationTests;

public class PostgreSqlSchemaTests
{
    [PostgresFact]
    public async Task IncludedColumns_AreNoKeyColumns()
    {
        var bundle = new PostgreSqlBundle();
        await using var provider = await bundle.Factory.CreateAsync(
            new TestFixture().PostgresConnectionString!, CancellationToken.None);
        var name = $"dba_{Guid.NewGuid():N}"[..14];

        await provider.ExecuteQueryAsync(
            $"CREATE TABLE {name} (a integer, b integer, c integer); CREATE INDEX ON {name} (b, a) INCLUDE (c);", CancellationToken.None);
        try
        {
            var index = Assert.Single(await bundle.CatalogQueries.GetAllIndexesAsync(provider, CancellationToken.None), i => i.TableName == name);
            Assert.Equal(("b, a", "c"), (index.Columns, index.IncludedColumns));
        }
        finally
        {
            await provider.ExecuteQueryAsync($"DROP TABLE {name}", CancellationToken.None);
        }
    }

    [PostgresFact]
    public async Task ColumnsAndTypes_CanBeScripted()
    {
        var bundle = new PostgreSqlBundle();
        await using var provider = await bundle.Factory.CreateAsync(
            new TestFixture().PostgresConnectionString!, CancellationToken.None);
        var name = $"dba_{Guid.NewGuid():N}"[..14];

        await provider.ExecuteQueryAsync($"""
            CREATE TYPE "{name}_E" AS ENUM ('it''s', 'b');
            CREATE TYPE {name}_c AS (street text, "Zip" varchar(10));
            CREATE TABLE {name} (e "{name}_E", tags text[], a integer, twice integer GENERATED ALWAYS AS (a * 2) STORED);
            """, CancellationToken.None);
        try
        {
            var columns = await bundle.CatalogQueries.GetAllColumnsAsync(provider, CancellationToken.None);
            Assert.Equal([$"\"{name}_E\"", "text[]", "integer", "integer"],
                columns.Where(c => c.Table == name).Select(c => c.DataType));
            Assert.Equal("(a * 2)", columns.Single(c => c.Table == name && c.Name == "twice").DefaultValue);

            var types = await bundle.CatalogQueries.GetUserDefinedTypesAsync(provider, CancellationToken.None);
            Assert.Equal($"CREATE TYPE public.\"{name}_E\" AS ENUM ('it''s', 'b');",
                types.Single(t => t.TypeName == $"{name}_E").Definition);
            Assert.Equal($"CREATE TYPE public.{name}_c AS (street text, \"Zip\" character varying(10));",
                types.Single(t => t.TypeName == $"{name}_c").Definition);
        }
        finally
        {
            await provider.ExecuteQueryAsync(
                $"DROP TABLE {name}; DROP TYPE \"{name}_E\"; DROP TYPE {name}_c;", CancellationToken.None);
        }
    }
}
