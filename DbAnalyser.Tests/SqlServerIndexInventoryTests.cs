using System.Data;
using DbAnalyser.Providers;
using DbAnalyser.Providers.SqlServer;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DbAnalyser.Tests;

public class SqlServerIndexInventoryTests
{
    [Fact]
    public async Task WithoutAccessToUsage_CountsAreUnknownInsteadOfZero()
    {
        var catalogOnly = new DataTable();
        foreach (var column in new[] { "SchemaName", "TableName", "IndexName", "IndexType", "Columns" })
            catalogOnly.Columns.Add(column);
        catalogOnly.Columns.Add("IsUnique", typeof(bool));
        catalogOnly.Columns.Add("IsClustered", typeof(int));
        catalogOnly.Rows.Add("dbo", "T", "IX_T", "NONCLUSTERED", "A", false, 0);

        var provider = Substitute.For<IDbProvider>();
        provider.ExecuteQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(catalogOnly);
        provider.ExecuteQueryAsync(Arg.Is<string>(sql => sql.Contains("dm_db_index_usage_stats")), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("VIEW DATABASE STATE permission denied"));

        var index = Assert.Single(await new SqlServerPerformanceQueries().GetIndexInventoryAsync(provider, CancellationToken.None));

        Assert.Equal("IX_T", index.IndexName);
        Assert.Equal((null, null, null, null), (index.UserSeeks, index.UserScans, index.UserLookups, index.UserUpdates));
    }
}
