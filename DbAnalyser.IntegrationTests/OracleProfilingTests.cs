using DbAnalyser.Providers;
using DbAnalyser.Analyzers;
using DbAnalyser.Models.Profiling;
using DbAnalyser.Models.Schema;
using DbAnalyser.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.IntegrationTests;

public class OracleProfilingTests : IAsyncLifetime
{
    private readonly string _connectionString = new TestFixture().OracleConnectionString;
    private readonly string _table = $"DBA_{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    public async Task InitializeAsync()
    {
        await ExecuteAsync($"""
            CREATE TABLE {_table} (N NUMBER, F FLOAT, BD BINARY_DOUBLE, V VARCHAR2(4000), NV NVARCHAR2(20), C CHAR(3),
                D DATE, TS TIMESTAMP(6), TZ TIMESTAMP(6) WITH TIME ZONE, LOB CLOB, R RAW(8))
            """);
        await ExecuteAsync($"INSERT INTO {_table} VALUES (1, 1, 1, 'a', 'a', 'aaa', DATE '2024-01-02', TIMESTAMP '2024-01-02 03:04:05', TIMESTAMP '2024-01-02 03:04:05 +01:00', 'x', HEXTORAW('00'))");
        await ExecuteAsync($"INSERT INTO {_table} VALUES (2, 2, 2, RPAD('b', 4000, 'b'), 'b', 'bbb', DATE '2025-01-02', TIMESTAMP '2025-01-02 03:04:05', TIMESTAMP '2025-01-02 03:04:05 +01:00', NULL, NULL)");
        await ExecuteAsync($"INSERT INTO {_table} (N) VALUES (NULL)");
    }

    public Task DisposeAsync() => ExecuteAsync($"DROP TABLE {_table} PURGE");

    [OracleFact]
    public async Task AnalyzeAsync_ProfilesOracleTypes()
    {
        var columns = await ProfileAsync();
        foreach (var name in new[] { "N", "F", "BD", "V", "NV", "C", "D", "TS", "TZ" })
        {
            Assert.Equal((name, 1L, 2L), (name, columns[name].NullCount, columns[name].DistinctCount));
            Assert.NotNull(columns[name].MinValue);
            Assert.NotNull(columns[name].MaxValue);
        }
        Assert.Equal(("1", "2"), (columns["N"].MinValue, columns["N"].MaxValue));
        Assert.Equal("2024-01-02 00:00:00", columns["D"].MinValue);
        Assert.Equal("2025-01-02 03:04:05", columns["TS"].MaxValue);
        Assert.Equal(2, columns["LOB"].NullCount);
        Assert.Equal(2, columns["R"].NullCount);
        // Not counted, which must not look like zero
        Assert.Null(columns["LOB"].DistinctCount);
        Assert.Null(columns["R"].DistinctCount);
    }

    [OracleFact]
    public async Task AnalyzeAsync_ProfilesTypesOfOracle23()
    {
        try
        {
            await ExecuteAsync($"ALTER TABLE {_table} ADD (FLAG BOOLEAN, DOC JSON, VEC VECTOR(2, FLOAT32))");
        }
        catch (OracleException) { return; } // older versions do not have these types

        await ExecuteAsync($"UPDATE {_table} SET FLAG = (N = 1), DOC = '{{\"a\":1}}', VEC = '[1,2]' WHERE N IS NOT NULL");

        var columns = await ProfileAsync();

        Assert.Equal((1, 2L), (columns["FLAG"].NullCount, columns["FLAG"].DistinctCount));
        Assert.Equal((1, null), (columns["DOC"].NullCount, columns["DOC"].DistinctCount));
        Assert.Equal((1, null), (columns["VEC"].NullCount, columns["VEC"].DistinctCount));
    }

    private async Task<Dictionary<string, ColumnProfile>> ProfileAsync()
    {
        var bundle = new OracleBundle();
        await using var provider = await bundle.Factory.CreateAsync(_connectionString, CancellationToken.None);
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
        result.Schema!.Tables = result.Schema.Tables.Where(t => t.TableName == _table).ToList();

        await new DataProfileAnalyzer().AnalyzeAsync(context, result);

        return Assert.Single(result.Profiles!).ColumnProfiles.ToDictionary(c => c.ColumnName);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var conn = new OracleConnection(OracleTestBase.WithOwnPool(_connectionString));
        await conn.OpenAsync();
        await using var cmd = new OracleCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
