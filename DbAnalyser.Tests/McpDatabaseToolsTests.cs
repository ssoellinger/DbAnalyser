using System.Text.Json;
using DbAnalyser.Analyzers;
using DbAnalyser.Mcp;
using DbAnalyser.Models.Quality;
using DbAnalyser.Models.Relationships;
using DbAnalyser.Models.Schema;
using DbAnalyser.Providers;
using ModelContextProtocol;
using NSubstitute;

namespace DbAnalyser.Tests;

public class McpDatabaseToolsTests
{
    private readonly IProviderBundle _bundle = Substitute.For<IProviderBundle>();
    private readonly IDbProvider _provider = Substitute.For<IDbProvider>();
    private readonly DatabaseSchema _schema = new();
    private readonly List<QualityIssue> _issues = [];
    private readonly List<string> _runs = [];
    private bool _qualityFails;

    public McpDatabaseToolsTests()
    {
        _provider.ServerName.Returns("server");
        _provider.DatabaseName.Returns("shop");
        _bundle.ProviderType.Returns("sqlserver");
        _bundle.Factory.CreateAsync(default!, default).ReturnsForAnyArgs(_provider);
        _bundle.Factory.SetDatabase(default!, default!).ReturnsForAnyArgs(call => $"database={call.ArgAt<string>(1)}");
        _bundle.Factory.NormalizeConnectionString(default!).ReturnsForAnyArgs(call => call.ArgAt<string>(0));
    }

    private DatabaseTools Tools(params IAnalyzer[] more)
    {
        var analyses = new DatabaseAnalyses(new ConnectionSettings(_bundle, "secret"),
        [
            new Fake("schema", r => r.Schema = _schema, _runs),
            new Fake("relationships", r => r.Relationships = new RelationshipMap(), _runs),
            new Fake("quality", r => { if (_qualityFails) throw new InvalidOperationException(); r.QualityIssues = _issues; }, _runs),
            .. more
        ]);
        return new DatabaseTools(analyses);
    }

    private void UseServerWith(params string[] databases)
    {
        _bundle.Factory.IsServerMode(default!).ReturnsForAnyArgs(true);
        _bundle.ServerQueries.EnumerateDatabasesAsync(default!, default).ReturnsForAnyArgs(databases.ToList());
    }

    private static TableInfo Table(string schema, string name, params string[] columns) => new(schema, name,
        columns.Select((c, i) => new ColumnInfo(c, "int", null, null, null, true, false, false, false, null, i + 1)).ToList(), [], []);

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public async Task Results_AreRememberedUntilRefresh()
    {
        var tools = Tools();
        await tools.GetOverview(default);
        await tools.SearchObjects("", default);
        Assert.Equal(["schema", "relationships", "quality"], _runs);

        await tools.Refresh(default);
        await tools.SearchObjects("", default);
        Assert.Equal(["schema", "relationships", "quality", "schema"], _runs);
    }

    [Fact]
    public async Task FailedAnalysis_IsNotRemembered()
    {
        var tools = Tools();
        _qualityFails = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.GetOverview(default));

        _qualityFails = false;
        Assert.Equal("shop", Parse(await tools.GetOverview(default)).GetProperty("database").GetString());
    }

    [Fact]
    public async Task ConnectionToOneDatabase_IsLimitedToIt()
    {
        var error = await Assert.ThrowsAsync<McpException>(() => Tools().GetOverview(default, "payroll"));
        Assert.Contains("Available: shop", error.Message);
        Assert.Equal("shop", Parse(await Tools().GetOverview(default, "SHOP")).GetProperty("database").GetString());
    }

    [Fact]
    public async Task ConnectionToServer_NeedsADatabase()
    {
        UseServerWith("a", "b");
        var error = await Assert.ThrowsAsync<McpException>(() => Tools().GetOverview(default));
        Assert.Contains("a, b", error.Message);

        await Tools().GetOverview(default, "b");
        await _bundle.Factory.Received().CreateAsync("database=b", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Names_MayBeShortQuotedOrInOtherCase()
    {
        _schema.Tables.AddRange([Table("dbo", "Orders", "Id"), Table("old", "Orders", "Id"), Table("dbo", "Customers", "Id"), Table("dbo", "customers", "Id")]);
        var tools = Tools();
        async Task<string?> Describe(string name) => Parse(await tools.DescribeTable(name, default)).GetProperty("table").GetString();

        Assert.Equal("dbo.Orders", await Describe("[dbo].[orders]"));
        Assert.Equal("dbo.customers", await Describe("customers"));
        Assert.Contains("dbo.Orders (table), old.Orders (table)", (await Assert.ThrowsAsync<McpException>(() => Describe("Orders"))).Message);
        Assert.Contains("Similar: dbo.Orders", (await Assert.ThrowsAsync<McpException>(() => Describe("dbo.Order"))).Message);
    }

    [Fact]
    public async Task Search_FindsColumnsAndSourceCode()
    {
        _schema.Tables.Add(Table("dbo", "Orders", "CustomerId"));
        _schema.StoredProcedures.Add(new StoredProcedureInfo("dbo", "Clean", "BEGIN\r\n  DELETE FROM Orders\r\nEND", null));
        var tools = Tools();
        async Task<List<string?>> Search(string text, string? type = null, bool code = false) =>
            Parse(await tools.SearchObjects(text, default, type, code)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList();

        Assert.Equal(["dbo.Orders.CustomerId"], await Search("customer"));
        Assert.Equal(["dbo.Orders"], await Search("orders", "table"));
        Assert.Contains("dbo.Clean", await Search("delete from", code: true));
        Assert.Contains("2: DELETE FROM Orders", await tools.SearchObjects("delete from", default, inSourceCode: true));
        Assert.Equal(["dbo.Orders", "dbo.Clean"], await Search(""));
    }

    [Fact]
    public async Task LongSourceCode_IsReturnedInParts()
    {
        var code = new string('a', 20_000) + "the end";
        _schema.StoredProcedures.Add(new StoredProcedureInfo("dbo", "Long", code, null));
        var tools = Tools();

        var first = Parse(await tools.GetSourceCode("Long", default));
        var second = Parse(await tools.GetSourceCode("Long", default, first.GetProperty("nextStart").GetInt32()));

        Assert.Equal("the end", second.GetProperty("sourceCode").GetString());
        Assert.False(second.TryGetProperty("nextStart", out _));
    }

    [Fact]
    public async Task Lists_SayHowMuchIsLeftOut()
    {
        _issues.AddRange(Enumerable.Range(1, 5).Select(i => new QualityIssue("Design", i == 5 ? IssueSeverity.Error : IssueSeverity.Info, $"t{i}", "", null)));
        var tools = Tools();

        var list = Parse(await tools.FindQualityIssues(default, limit: 2));
        Assert.Equal((5, 2), (list.GetProperty("total").GetInt32(), list.GetProperty("shown").GetInt32()));
        Assert.Equal("t5", list.GetProperty("items")[0].GetProperty("objectName").GetString());
        Assert.Equal(1, Parse(await tools.FindQualityIssues(default, "Error")).GetProperty("total").GetInt32());
        Assert.Contains("info, warning, error", (await Assert.ThrowsAsync<McpException>(() => tools.FindQualityIssues(default, "2"))).Message);
    }

    [Fact]
    public async Task ErrorsWhileReadingData_AreNotRepeated()
    {
        _schema.Tables.Add(Table("dbo", "Orders", "Id"));
        var profiling = new Fake("profiling", _ => throw new DataException(), _runs);

        var error = await Assert.ThrowsAsync<McpException>(() => Tools(profiling).ProfileTable("Orders", default));

        Assert.DoesNotContain("Smith", error.ToString());
    }

    private class DataException() : System.Data.Common.DbException("Conversion failed when converting the value 'Smith'");

    [Fact]
    public async Task SourceCode_OfSeveralWithTheSameName_IsReturnedTogether()
    {
        _schema.Functions.AddRange([new FunctionInfo("public", "f", "", "f(int)", null), new FunctionInfo("public", "f", "", "f(text)", null)]);
        _schema.StoredProcedures.Add(new StoredProcedureInfo("public", "hidden", "", null));
        var tools = Tools();

        Assert.Equal("f(int)\n\nf(text)", Parse(await tools.GetSourceCode("f", default)).GetProperty("sourceCode").GetString());
        Assert.Contains("VIEW DEFINITION", (await Assert.ThrowsAsync<McpException>(() => tools.GetSourceCode("hidden", default))).Message);
    }

    private class Fake(string name, Action<AnalysisResult> fill, List<string> runs) : IAnalyzer
    {
        public string Name => name;

        public Task AnalyzeAsync(AnalysisContext context, AnalysisResult result, CancellationToken ct = default)
        {
            runs.Add(name);
            fill(result);
            return Task.CompletedTask;
        }
    }
}
