using DbAnalyser.Analyzers;
using DbAnalyser.Models.Quality;
using DbAnalyser.Models.Relationships;
using DbAnalyser.Models.Schema;
using DbAnalyser.Models.Usage;
using DbAnalyser.Providers;
using NSubstitute;

namespace DbAnalyser.Tests;

/// <summary>Wrong advice is worse than none.</summary>
public class AdviceTests
{
    // ── Likely foreign keys ──

    [Theory]
    [InlineData("CategoryId", "Categories", "Id", true)]
    [InlineData("Category_Id", "Category", "Id", true)]
    [InlineData("AddressId", "Addresses", "Id", true)]
    [InlineData("SourceCustomerId", "Customers", "Id", true)]
    [InlineData("OrderID", "Orders", "Id", true)]
    [InlineData("OrderNo", "Orders", "Id", false)]
    [InlineData("OrderNo", "Orders", "OrderNo", true)]
    [InlineData("CustomerKey", "Customers", "CustomerKey", true)]
    [InlineData("Id", "Orders", "Id", false)]
    public async Task LikelyForeignKeys_FollowTheNames(string column, string table, string key, bool expected)
    {
        var found = await RelationshipsAsync("sqlserver", Table("dbo", "Source", Column(column)), Table("dbo", table, Column(key, isKey: true)));
        Assert.Equal(expected, found.ImplicitRelationships.Count == 1);
    }

    [Fact]
    public async Task LikelyForeignKeys_NeedAKeyOfOneColumn()
    {
        var product = Table("dbo", "Products", Column("TenantId", isKey: true), Column("ProductId", isKey: true));
        Assert.Empty((await RelationshipsAsync("sqlserver", product, Table("dbo", "Lines", Column("ProductId")))).ImplicitRelationships);
    }

    [Fact]
    public async Task LikelyForeignKeys_PreferTheOwnSchema_AndDoNotGuess()
    {
        var sales = Table("sales", "Customers", Column("Id", isKey: true));
        var import = Table("import", "Customers", Column("Id", isKey: true));

        var own = await RelationshipsAsync("sqlserver", sales, import, Table("sales", "Orders", Column("CustomerId")));
        Assert.Equal("sales", Assert.Single(own.ImplicitRelationships).ToSchema);
        Assert.Empty((await RelationshipsAsync("sqlserver", sales, import, Table("web", "Orders", Column("CustomerId")))).ImplicitRelationships);
    }

    [Theory]
    [InlineData("integer", "bigint", true)]
    [InlineData("uuid", "bigint", false)]
    public async Task LikelyForeignKeys_CompareTypes(string columnType, string keyType, bool expected)
    {
        var found = await RelationshipsAsync("postgresql",
            Table("public", "orders", Column("customer_id", columnType)), Table("public", "customers", Column("id", keyType, isKey: true)));
        Assert.Equal(expected, found.ImplicitRelationships.Count == 1);
    }

    [Fact]
    public async Task ForeignKeySql_IsNotSuggested_WhenSqlServerWouldRefuseIt()
    {
        var issues = await QualityAsync("sqlserver", Table("dbo", "Lines", Column("OrderId", "bigint")), Table("dbo", "Orders", Column("Id", isKey: true)));
        Assert.StartsWith("Not possible as it is", issues.Single(i => i.Category == "Referential Integrity").Recommendation);
    }

    // ── Quality ──

    [Theory]
    [InlineData("sqlserver", "Order", true)]
    [InlineData("sqlserver", "Status", false)]
    [InlineData("sqlserver", "Name", false)]
    [InlineData("sqlserver", "Date", false)]
    [InlineData("oracle", "DATE", true)]
    [InlineData("postgresql", "value", false)]
    [InlineData("postgresql", "user", true)]
    public async Task OnlyReservedWords_NeedQuotes(string provider, string column, bool expected)
    {
        var issues = await QualityAsync(provider, Table("dbo", "T", Column("Id", isKey: true), Column(column)));
        Assert.Equal(expected, issues.Any(i => i.Description.Contains("reserved")));
    }

    [Theory]
    [InlineData("B,A", false)]
    [InlineData("A,B,C", false)]
    [InlineData("A,C,B", true)]
    [InlineData("A", true)]
    public async Task ForeignKeyOfTwoColumns_NeedsOneIndex(string indexColumns, bool isReported)
    {
        ForeignKeyInfo Fk(string column) => new("FK", "dbo", "T", column, "dbo", "P", column, "NO ACTION", "NO ACTION");
        var table = new TableInfo("dbo", "T", [Column("A"), Column("B"), Column("C")],
            [new IndexInfo("IX", "NONCLUSTERED", false, false, [.. indexColumns.Split(',')])], [Fk("A"), Fk("B")]);
        Assert.Equal(isReported, (await QualityAsync("sqlserver", table)).Any(i => i.Description.Contains("has no index")));
    }

    [Theory]
    [InlineData("([A] IS NOT NULL)", false)]
    [InlineData("(\"A\" IS NOT NULL)", false)]
    [InlineData("([A]>(5))", true)]
    [InlineData("([B] IS NOT NULL)", true)]
    public async Task ForeignKeyIndex_MayLeaveOutEmptyValues(string filter, bool isReported)
    {
        var table = new TableInfo("dbo", "T", [Column("A"), Column("B")], [new IndexInfo("IX", "NONCLUSTERED", false, false, ["A"]) { Filter = filter }],
            [new ForeignKeyInfo("FK", "dbo", "T", "A", "dbo", "P", "Id", "NO ACTION", "NO ACTION")]);
        Assert.Equal(isReported, (await QualityAsync("sqlserver", table)).Any(i => i.Description.Contains("has no index")));
    }

    // ── Usage ──

    [Theory]
    [InlineData(50, 2, UsageLevel.Active)]   // read, even though it has few rows and the server runs only since yesterday
    [InlineData(5, 200, UsageLevel.Unknown)] // profiling the table counts as reading it
    [InlineData(0, 2, UsageLevel.Unknown)]   // rows alone say nothing
    public async Task Usage_IsNotJudgedByTheNumberOfRows(long reads, int days, UsageLevel expected)
    {
        var context = Context("sqlserver", days);
        context.PerformanceQueries.GetTableUsageStatsAsync(default!, default).ReturnsForAnyArgs([new TableUsageRow("dbo", "Orders", reads, 0, null, null, null)]);
        context.CatalogQueries.GetRowCountsAsync(default!, default).ReturnsForAnyArgs([new RowCountRow("dbo", "Orders", 12)]);
        // One relationship is no hint in either direction
        var orders = new TableInfo("dbo", "Orders", [Column("Id", isKey: true)], [],
            [new ForeignKeyInfo("FK", "dbo", "Orders", "CustomerId", "dbo", "Customers", "Id", "", "")]);
        var result = new AnalysisResult { Schema = new DatabaseSchema { Tables = [orders] } };

        await new UsageAnalyzer().AnalyzeAsync(context, result);

        Assert.Equal(expected, result.UsageAnalysis!.Objects.Single(o => o.ObjectName == "dbo.Orders").UsageLevel);
    }

    // ── Indexes ──

    [Theory]
    [InlineData("CustomerId", 60, null)]              // supports a foreign key
    [InlineData("Remark", 60, "DROP INDEX")]
    [InlineData("Remark", null, "It is not known")]
    public async Task UnusedIndexes_AreOnlyDroppedWithEvidence(string column, int? days, string? expected)
    {
        var context = Context("sqlserver", days);
        context.PerformanceQueries.GetIndexInventoryAsync(default!, default).ReturnsForAnyArgs(
            [new Models.Indexing.IndexInventoryItem("dbo", "Orders", "IX", "NONCLUSTERED", false, false, column, 0, 0, 0, 5, 8)]);
        context.PerformanceQueries.GetMissingIndexesAsync(default!, default).ReturnsForAnyArgs([]);
        var orders = new TableInfo("dbo", "Orders", [], [], [new ForeignKeyInfo("FK", "dbo", "Orders", "CustomerId", "dbo", "Customers", "Id", "", "")]);
        var result = new AnalysisResult { Schema = new DatabaseSchema { Tables = [orders] } };

        await new IndexingAnalyzer().AnalyzeAsync(context, result);

        if (expected is null) Assert.Empty(result.IndexRecommendations!);
        else Assert.StartsWith(expected, Assert.Single(result.IndexRecommendations!).Recommendation);
    }

    // ── Profiling ──

    [Fact]
    public async Task Profiling_LeavesOutHugeTables()
    {
        var context = Context("sqlserver", 60);
        context.CatalogQueries.GetRowCountsAsync(default!, default).ReturnsForAnyArgs(
            [new RowCountRow("dbo", "Huge", DataProfileAnalyzer.MaximumRows + 1), new RowCountRow("dbo", "Small", 1)]);
        context.Provider.ExecuteScalarAsync(default!, default).ReturnsForAnyArgs(0L);
        var result = new AnalysisResult { Schema = new DatabaseSchema { Tables = [Table("dbo", "Huge", Column("A")), Table("dbo", "Small", Column("A"))] } };

        await new DataProfileAnalyzer().AnalyzeAsync(context, result);

        Assert.Equal([true, false], result.Profiles!.Select(p => p.IsTooLarge));
        await context.Provider.ReceivedWithAnyArgs(1).ExecuteScalarAsync(default!, default);
    }

    // ── Dependencies ──

    [Theory]
    [InlineData("SELECT * FROM Orders", "sales.Orders")]
    [InlineData("SELECT * FROM dbo.Orders", "dbo.Orders")]
    [InlineData("-- FROM Orders\nSELECT 1 /* JOIN dbo.Orders */", "")]
    [InlineData("SELECT 'copied from Orders yesterday' FROM [Order Details]", "dbo.Order Details,sales.Orders")] // a text may be SQL
    [InlineData("RAISERROR('Could not delete Orders, because it is used', 16, 1)", "")]
    [InlineData("SET @s = 'SELECT 1; ' + '  DELETE FROM dbo.Orders WHERE A = ' + @a", "dbo.Orders")]
    [InlineData("SELECT * FROM dbo.Orders o, [dbo].[Order Details] AS d", "dbo.Order Details,dbo.Orders")]
    [InlineData("EXEC('UPDATE dbo.Orders SET A = 1')", "dbo.Orders")]
    [InlineData("INSERT dbo.Orders SELECT 1", "dbo.Orders")]
    [InlineData("DELETE o FROM dbo.Orders o", "dbo.Orders")]
    [InlineData("EXEC @r = dbo.Recalc", "dbo.Recalc")]
    [InlineData("SELECT * FROM Archive.dbo.Orders", "Archive.dbo.Orders")]
    [InlineData("SELECT * FROM Archive..Orders", "Archive.dbo.Orders")]
    [InlineData("SELECT * FROM Main.dbo.Orders", "dbo.Orders")]
    [InlineData("SELECT DATEFROMPARTS(1, 2, 3), x.FromOrders FROM Unknown x", "")]
    public async Task Dependencies_AreFoundInTheSource(string sql, string expected)
    {
        var schema = new DatabaseSchema
        {
            DatabaseName = "Main",
            Tables = [Table("dbo", "Orders"), Table("sales", "Orders"), Table("dbo", "Order Details")],
            StoredProcedures = [new StoredProcedureInfo("dbo", "Recalc", "", null), new StoredProcedureInfo("sales", "P", sql, null)]
        };
        var found = (await RelationshipsAsync("sqlserver", schema)).ViewDependencies.Select(d => d.ToFullName).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(expected, string.Join(',', found));
    }

    [Fact]
    public async Task Dependencies_OfPostgreSqlFunctions()
    {
        var schema = new DatabaseSchema
        {
            DatabaseName = "main",
            Tables = [Table("public", "orders"), Table("public", "Order Lines")],
            Functions =
            [
                new FunctionInfo("public", "total", "", "", null),
                new FunctionInfo("app", "f", "", "BEGIN RAISE NOTICE E'it\\'s fine'; UPDATE orders SET a = total(1); DELETE FROM ONLY \"Order Lines\"; END", null)
            ]
        };
        var found = (await RelationshipsAsync("postgresql", schema)).ViewDependencies.Select(d => d.ToName).Order(StringComparer.Ordinal);
        Assert.Equal(["Order Lines", "orders", "total"], found);
    }

    // ── Helpers ──

    private static ColumnInfo Column(string name, string type = "int", bool isKey = false) =>
        new(name, type, null, null, null, false, isKey, false, false, null, 1);

    private static TableInfo Table(string schema, string name, params ColumnInfo[] columns) => new(schema, name, [.. columns], [], []);

    private static AnalysisContext Context(string provider, int? days)
    {
        var server = Substitute.For<IServerQueries>();
        server.GetServerUptimeAsync(default!, default).ReturnsForAnyArgs((days is null ? null : DateTime.UtcNow.AddDays(-days.Value), days));
        var catalog = Substitute.For<ICatalogQueries>();
        catalog.GetObjectDependenciesAsync(default!, default).ReturnsForAnyArgs([]);
        var performance = Substitute.For<IPerformanceQueries>();
        performance.GetUsageNoticeAsync(default!, default).ReturnsForAnyArgs((string?)null);
        performance.GetProcExecutionStatsAsync(default!, default).ReturnsForAnyArgs([]);
        performance.GetFunctionExecutionStatsAsync(default!, default).ReturnsForAnyArgs([]);
        return new AnalysisContext
        {
            Provider = Substitute.For<IDbProvider>(),
            CatalogQueries = catalog,
            PerformanceQueries = performance,
            ServerQueries = server,
            ProviderType = provider
        };
    }

    private static Task<RelationshipMap> RelationshipsAsync(string provider, params TableInfo[] tables) =>
        RelationshipsAsync(provider, new DatabaseSchema { Tables = [.. tables] });

    private static async Task<RelationshipMap> RelationshipsAsync(string provider, DatabaseSchema schema)
    {
        var result = new AnalysisResult { Schema = schema };
        await new RelationshipAnalyzer().AnalyzeAsync(Context(provider, 60), result);
        return result.Relationships!;
    }

    private static async Task<List<QualityIssue>> QualityAsync(string provider, params TableInfo[] tables)
    {
        var result = new AnalysisResult { Schema = new DatabaseSchema { Tables = [.. tables] } };
        result.Relationships = await RelationshipsAsync(provider, result.Schema);
        await new QualityAnalyzer().AnalyzeAsync(Context(provider, 60), result);
        return result.QualityIssues!;
    }
}
