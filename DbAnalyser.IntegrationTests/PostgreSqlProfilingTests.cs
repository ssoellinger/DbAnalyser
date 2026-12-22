using DbAnalyser.Analyzers;
using DbAnalyser.Providers;
using DbAnalyser.Providers.PostgreSql;

namespace DbAnalyser.IntegrationTests;

public class PostgreSqlProfilingTests
{
    [PostgresFact]
    public async Task AnalyzeAsync_ProfilesPostgreSqlTypes()
    {
        var bundle = new PostgreSqlBundle();
        await using var provider = await bundle.Factory.CreateAsync(
            new TestFixture().PostgresConnectionString!, CancellationToken.None);
        var table = $"dba_{Guid.NewGuid():N}"[..14];

        await provider.ExecuteQueryAsync($"""
            CREATE TABLE {table} (i integer, s smallint, b bigint, n numeric(10,2), r real, dp double precision, m money,
                c char(3), v varchar(20), t text, d date, ts timestamp, tz timestamptz, ti time, tiz timetz,
                bo boolean, u uuid, j json, jb jsonb, a integer[])
            """, CancellationToken.None);
        try
        {
            await provider.ExecuteQueryAsync($$"""
                INSERT INTO {{table}} VALUES
                (1, 1, 1, 1, 1, 1, 1, 'aaa', 'a', 'a', '2024-01-02', '2024-01-02 03:04:05', '2024-01-02 03:04:05Z', '01:00', '01:00Z',
                 false, '00000000-0000-0000-0000-000000000001', '{}', '{}', '{1}'),
                (2, 2, 2, 2, 2, 2, 2, 'bbb', 'b', 'b', '2025-01-02', '2025-01-02 03:04:05', '2025-01-02 03:04:05Z', '02:00', '02:00Z',
                 true, '00000000-0000-0000-0000-000000000002', NULL, NULL, NULL)
                """, CancellationToken.None);
            await provider.ExecuteQueryAsync($"INSERT INTO {table} (i) VALUES (NULL)", CancellationToken.None);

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
            result.Schema!.Tables = result.Schema.Tables.Where(t => t.TableName == table).ToList();

            await new DataProfileAnalyzer().AnalyzeAsync(context, result);

            var columns = Assert.Single(result.Profiles!).ColumnProfiles.ToDictionary(c => c.ColumnName);
            foreach (var name in new[] { "i", "s", "b", "n", "r", "dp", "m", "c", "v", "t", "d", "ts", "tz", "ti", "tiz" })
            {
                Assert.Equal((name, 1L, 2L), (name, columns[name].NullCount, columns[name].DistinctCount));
                Assert.NotNull(columns[name].MinValue);
                Assert.NotNull(columns[name].MaxValue);
            }
            Assert.Equal(("1", "2"), (columns["i"].MinValue, columns["i"].MaxValue));
            foreach (var name in new[] { "bo", "u" })
                Assert.Equal((name, 1L, 2L), (name, columns[name].NullCount, columns[name].DistinctCount));
            foreach (var name in new[] { "j", "jb", "a" })
                Assert.Equal((name, 2L), (name, columns[name].NullCount));
        }
        finally
        {
            await provider.ExecuteQueryAsync($"DROP TABLE {table}", CancellationToken.None);
        }
    }
}
