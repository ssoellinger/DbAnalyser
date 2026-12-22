using DbAnalyser.Analyzers;
using DbAnalyser.Models.Indexing;
using DbAnalyser.Providers;
using DbAnalyser.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.IntegrationTests;

public class OracleIndexingTests : IAsyncLifetime
{
    private readonly string _connectionString = new TestFixture().OracleConnectionString;
    private readonly string _table = $"DBA_{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    private string Organized => $"{_table}_O";

    public async Task InitializeAsync()
    {
        await ExecuteAsync($"CREATE TABLE {_table} (ID NUMBER CONSTRAINT {_table}_PK PRIMARY KEY, A NUMBER, B VARCHAR2(20), DOC CLOB)");
        await ExecuteAsync($"INSERT INTO {_table} VALUES (1, 1, 'x', 'x')");
        await ExecuteAsync($"CREATE INDEX {_table}_1 ON {_table} (A)");
        await ExecuteAsync($"CREATE INDEX {_table}_2 ON {_table} (A, B)");
        await ExecuteAsync($"CREATE INDEX {_table}_3 ON {_table} (ID, A)");
        await ExecuteAsync($"CREATE INDEX {_table}_4 ON {_table} (UPPER(B), A DESC)");
        await ExecuteAsync($"CREATE TABLE {Organized} (ID NUMBER CONSTRAINT {Organized}_PK PRIMARY KEY) ORGANIZATION INDEX");
    }

    public Task DisposeAsync() => OracleTestBase.DropAllAsync(_connectionString, _table);

    [OracleFact]
    public async Task AnalyzeAsync_ListsIndexesAndRedundantOnes()
    {
        var owner = new OracleConnectionStringBuilder(_connectionString).UserID.ToUpperInvariant();
        var result = await AnalyzeAsync();

        Assert.All(result.IndexInventory!, i => Assert.Equal(owner, i.SchemaName));
        var indexes = result.IndexInventory!.Where(i => i.TableName == _table).ToDictionary(i => i.IndexName);
        Assert.Equal(
            [$"{_table}_1:A", $"{_table}_2:A, B", $"{_table}_3:ID, A", $"{_table}_4:UPPER(\"B\"), A DESC", $"{_table}_PK:ID"],
            indexes.Values.Select(i => $"{i.IndexName}:{i.Columns}").Order(StringComparer.Ordinal));
        Assert.True(indexes[$"{_table}_PK"].IsUnique);
        Assert.False(indexes[$"{_table}_1"].IsUnique);
        Assert.All(indexes.Values, i => Assert.True(i.SizeKB > 0));

        // Oracle does not count these, and the number of uses only if the user may read it
        Assert.All(indexes.Values, i => Assert.Equal((null, null, null), (i.UserSeeks, i.UserLookups, i.UserUpdates)));
        var usageIsReadable = await CanReadAsync("DBA_INDEX_USAGE");
        Assert.All(indexes.Values, i => Assert.Equal(usageIsReadable, i.UserScans.HasValue));
        Assert.True(Assert.Single(result.IndexInventory!, i => i.TableName == Organized).IsClustered);

        // The primary key is also a prefix of index 3, but must not be suggested for removal
        var redundant = Assert.Single(result.IndexRecommendations!, r => r.TableName == _table);
        Assert.Equal(("Duplicate", $"{_table}_1"), (redundant.Category, redundant.IndexName));
    }

    [OracleFact]
    public async Task AnalyzeAsync_SuggestsIndexesForForeignKeysWithoutOne()
    {
        var parent = $"{_table}_P";
        var child = $"{_table}_C";
        await ExecuteAsync($"CREATE TABLE {parent} (X NUMBER, Y NUMBER, CONSTRAINT {parent}_PK PRIMARY KEY (X, Y))");
        await ExecuteAsync($"""
            CREATE TABLE {child} (
                A NUMBER, B NUMBER, C NUMBER, D NUMBER, "long column name" NUMBER,
                CONSTRAINT {child}_AB FOREIGN KEY (A, B) REFERENCES {parent},
                CONSTRAINT {child}_CD FOREIGN KEY (C, D) REFERENCES {parent},
                CONSTRAINT {child}_EA FOREIGN KEY ("long column name", A) REFERENCES {parent})
            """);
        // Serves the key in any order, as long as its columns come first
        await ExecuteAsync($"CREATE INDEX {child}_1 ON {child} (B, A, C)");
        // Does not: another column is in between
        await ExecuteAsync($"CREATE INDEX {child}_2 ON {child} (C, A, D)");

        var missing = await MissingAsync(child);

        Assert.Equal(["C, D", "long column name, A"], missing.Select(r => r.EqualityColumns!).Order(StringComparer.Ordinal));
        Assert.All(missing, r => Assert.Null(r.ImpactScore)); // not measured

        foreach (var recommendation in missing)
            await ExecuteAsync(recommendation.Recommendation!);
        Assert.Empty(await MissingAsync(child));
    }

    private async Task<List<IndexRecommendation>> MissingAsync(string table) =>
        (await AnalyzeAsync()).IndexRecommendations!.Where(r => r.TableName == table && r.Category == "Missing").ToList();

    private async Task<AnalysisResult> AnalyzeAsync()
    {
        var bundle = new OracleBundle();
        var owner = new OracleConnectionStringBuilder(_connectionString).UserID.ToUpperInvariant();
        await using var provider = await bundle.Factory.CreateAsync(
            bundle.Factory.SetDatabase(_connectionString, owner), CancellationToken.None);
        var context = new AnalysisContext
        {
            Provider = provider,
            CatalogQueries = bundle.CatalogQueries,
            PerformanceQueries = bundle.PerformanceQueries,
            ServerQueries = bundle.ServerQueries,
            ProviderType = bundle.ProviderType
        };
        var result = new AnalysisResult();
        await new SchemaAnalyzer().AnalyzeAsync(context, result);

        await new IndexingAnalyzer().AnalyzeAsync(context, result);
        return result;
    }

    private async Task<bool> CanReadAsync(string view)
    {
        try { await ExecuteAsync($"SELECT 1 FROM {view} WHERE ROWNUM = 1"); return true; }
        catch (OracleException ex) when (ex.Number is 942 or 1031) { return false; }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var conn = new OracleConnection(OracleTestBase.WithOwnPool(_connectionString));
        await conn.OpenAsync();
        await using var cmd = new OracleCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
