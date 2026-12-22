using DbAnalyser.Providers;
using DbAnalyser.Providers.Oracle;
using DbAnalyser.Providers.PostgreSql;
using DbAnalyser.Providers.SqlServer;

namespace DbAnalyser.Tests;

public class ColumnProfileLevelTests
{
    [Theory]
    [InlineData("nvarchar", ColumnProfileLevel.MinMax)]
    [InlineData("bit", ColumnProfileLevel.DistinctCount)]
    [InlineData("text", ColumnProfileLevel.NullCount)]
    [InlineData("xml", ColumnProfileLevel.NullCount)]
    public void SqlServer(string dataType, ColumnProfileLevel expected) =>
        Assert.Equal(expected, new SqlServerCatalogQueries().GetProfileLevel(dataType));

    [Theory]
    [InlineData("integer", ColumnProfileLevel.MinMax)]
    [InlineData("text", ColumnProfileLevel.MinMax)]
    [InlineData("boolean", ColumnProfileLevel.DistinctCount)]
    [InlineData("json", ColumnProfileLevel.NullCount)]
    public void PostgreSql(string dataType, ColumnProfileLevel expected) =>
        Assert.Equal(expected, new PostgreSqlCatalogQueries().GetProfileLevel(dataType));

    [Theory]
    [InlineData("NUMBER", ColumnProfileLevel.MinMax)]
    [InlineData("TIMESTAMP(6)", ColumnProfileLevel.MinMax)]
    [InlineData("TIMESTAMP(6) WITH TIME ZONE", ColumnProfileLevel.MinMax)]
    [InlineData("CLOB", ColumnProfileLevel.NullCount)]
    [InlineData("BOOLEAN", ColumnProfileLevel.DistinctCount)]
    [InlineData("JSON", ColumnProfileLevel.NullCount)]
    public void Oracle(string dataType, ColumnProfileLevel expected) =>
        Assert.Equal(expected, new OracleCatalogQueries().GetProfileLevel(dataType));
}
