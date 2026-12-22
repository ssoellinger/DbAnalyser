using DbAnalyser.Providers.Oracle;

namespace DbAnalyser.Tests;

public class OracleSchemaFilterTests
{
    // Oracle prepares every new query text again, which takes about a second each in version 23
    [Fact]
    public async Task QueryText_IsTheSameForEverySchema()
    {
        await using var provider = new OracleProvider();

        await provider.ChangeDatabaseAsync("A");
        var first = OracleCatalogQueries.SchemaFilter(provider, "OWNER");
        await provider.ChangeDatabaseAsync("B");
        var second = OracleCatalogQueries.SchemaFilter(provider, "OWNER");

        Assert.Equal(first, second);
        Assert.Contains("OWNER = :", first);
    }
}
