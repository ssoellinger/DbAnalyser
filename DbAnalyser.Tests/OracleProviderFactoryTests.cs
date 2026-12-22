using DbAnalyser.Providers.Oracle;

namespace DbAnalyser.Tests;

public class OracleProviderFactoryTests
{
    private const string BaseConnectionString = "Data Source=localhost:1521/XEPDB1;User Id=app;Password=p;w=1";
    private readonly OracleProviderFactory _factory = new();

    [Theory]
    [InlineData("HR")]
    [InlineData("OPS$ORACLE")]
    [InlineData("Odd;Name=1")]
    public void SetDatabase_StoresSchema_AndLeavesConnectionStringIntact(string schema)
    {
        var (connectionString, parsedSchema) = OracleSchemaScope.Parse(_factory.SetDatabase(BaseConnectionString, schema));

        Assert.Equal(schema, parsedSchema);
        Assert.Equal(BaseConnectionString, connectionString);
    }

    [Fact]
    public void SetDatabase_ReplacesPreviousSchema()
    {
        var scoped = _factory.SetDatabase(_factory.SetDatabase(BaseConnectionString, "OLD"), "NEW");

        Assert.Equal((BaseConnectionString, "NEW"), OracleSchemaScope.Parse(scoped));
    }

    [Fact]
    public void SetDatabase_EmptyName_RemovesSchema()
    {
        Assert.Equal(BaseConnectionString, _factory.SetDatabase(_factory.SetDatabase(BaseConnectionString, "HR"), ""));
    }

    [Fact]
    public void NormalizeConnectionString_KeepsSchema()
    {
        var scoped = _factory.SetDatabase("Data Source=localhost:1521/XEPDB1;User Id=app;Password=pw", "HR");

        Assert.Equal("HR", OracleSchemaScope.Parse(_factory.NormalizeConnectionString(scoped)).Schema);
    }
}
