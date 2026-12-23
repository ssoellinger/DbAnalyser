using System.Diagnostics;
using DbAnalyser.Providers;
using DbAnalyser.Providers.PostgreSql;
using DbAnalyser.Providers.SqlServer;

namespace DbAnalyser.IntegrationTests;

/// <summary>The number of rows to show must never change what a statement does.</summary>
public class RowLimitTests
{
    /// <summary>Only writes to temporary tables, because the configured server may be a real one.</summary>
    [SqlServerFact]
    public async Task SqlServer_CopiesAllRows()
    {
        var connection = new TestFixture().ConnectionString!;
        await using var provider = new SqlServerProvider();

        var result = await provider.ExecuteQueryFullAsync(
            "SELECT TOP 5000 a.object_id AS id INTO #copy FROM sys.all_columns a CROSS JOIN sys.all_columns b\nSELECT COUNT(*) FROM #copy", connection, maxRows: 10);

        Assert.Equal(5000, result.ResultSets[^1].Rows[0][0]);
    }

    [SqlServerFact]
    public async Task SqlServer_StopsAPlainQueryEarly()
    {
        var connection = new TestFixture().ConnectionString!;
        await using var provider = new SqlServerProvider();
        var time = Stopwatch.StartNew();

        // Billions of rows
        var result = await provider.ExecuteQueryFullAsync(
            "SELECT a.name FROM sys.all_columns a CROSS JOIN sys.all_columns b CROSS JOIN sys.all_columns c", connection, maxRows: 100, timeoutSeconds: 20);

        var table = Assert.Single(result.ResultSets);
        Assert.Equal(100, table.Rows.Count);
        Assert.True(ReaderColumnHelper.IsTruncated(table));
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(10), $"Took {time.Elapsed}");
    }

    [SqlServerFact]
    public async Task SqlServer_ExactlyAsManyRowsAsAllowed_AreNotTruncated()
    {
        await using var provider = new SqlServerProvider();
        var result = await provider.ExecuteQueryFullAsync("SELECT 1 AS a UNION SELECT 2", new TestFixture().ConnectionString!, maxRows: 2);
        Assert.False(ReaderColumnHelper.IsTruncated(result.ResultSets[0]));
    }

    [PostgresFact]
    public async Task PostgreSql_WritesAllRows_AndStopsAPlainQueryEarly()
    {
        var connection = new TestFixture().PostgresConnectionString!;
        await using var provider = new PostgreSqlProvider();
        var name = $"dba_{Guid.NewGuid():N}"[..14];
        try
        {
            await provider.ExecuteQueryFullAsync($"CREATE TABLE {name} (id integer)", connection);
            await provider.ExecuteQueryFullAsync(
                $"WITH x AS (SELECT generate_series(1, 3000) AS id) INSERT INTO {name} SELECT id FROM x RETURNING id", connection, maxRows: 10);
            Assert.Equal(3000L, await CountAsync());

            var time = Stopwatch.StartNew();
            var result = await provider.ExecuteQueryFullAsync($"SELECT a.id FROM {name} a, {name} b, {name} c", connection, maxRows: 100, timeoutSeconds: 20);
            Assert.Equal(100, Assert.Single(result.ResultSets).Rows.Count);
            Assert.True(time.Elapsed < TimeSpan.FromSeconds(10), $"Took {time.Elapsed}");
        }
        finally
        {
            await provider.ExecuteQueryFullAsync($"DROP TABLE IF EXISTS {name}", connection);
        }

        async Task<object> CountAsync() => (await provider.ExecuteQueryFullAsync($"SELECT count(*) FROM {name}", connection)).ResultSets[0].Rows[0][0];
    }

    [PostgresFact]
    public async Task PostgreSql_KeepsWhatAViewWrites()
    {
        var connection = new TestFixture().PostgresConnectionString!;
        await using var provider = new PostgreSqlProvider();
        var name = $"dba_{Guid.NewGuid():N}"[..14];
        try
        {
            await provider.ExecuteQueryFullAsync($"""
                CREATE TABLE {name} (id integer);
                CREATE FUNCTION {name}_f(i integer) RETURNS integer LANGUAGE sql AS $$ INSERT INTO {name} VALUES (i) RETURNING id $$;
                CREATE VIEW {name}_v AS SELECT {name}_f(g) AS id FROM generate_series(1, 20000) g;
                """, connection);

            var result = await provider.ExecuteQueryFullAsync($"SELECT * FROM {name}_v", connection, maxRows: 10);

            Assert.Equal(10, result.ResultSets[0].Rows.Count);
            Assert.Equal(20000L, (await provider.ExecuteQueryFullAsync($"SELECT count(*) FROM {name}", connection)).ResultSets[0].Rows[0][0]);
        }
        finally
        {
            await provider.ExecuteQueryFullAsync($"DROP VIEW IF EXISTS {name}_v; DROP FUNCTION IF EXISTS {name}_f; DROP TABLE IF EXISTS {name}", connection);
        }
    }

    [PostgresFact]
    public async Task PostgreSql_PlanRunsNothing()
    {
        var connection = new TestFixture().PostgresConnectionString!;
        await using var provider = new PostgreSqlProvider();
        var name = $"dba_{Guid.NewGuid():N}"[..14];
        try
        {
            await provider.ExecuteQueryFullAsync($"CREATE TABLE {name} (id integer); INSERT INTO {name} VALUES (1)", connection);

            var several = await provider.ExecuteQueryFullAsync($"SELECT 1; DELETE FROM {name}", connection, showPlan: true);
            Assert.Null(several.ExecutionPlan);
            var single = await provider.ExecuteQueryFullAsync($"DELETE FROM {name}", connection, showPlan: true);
            Assert.Contains("Delete on", single.ExecutionPlan);

            var count = await provider.ExecuteQueryFullAsync($"SELECT count(*) FROM {name}", connection);
            Assert.Equal(1L, count.ResultSets[0].Rows[0][0]);
        }
        finally
        {
            await provider.ExecuteQueryFullAsync($"DROP TABLE IF EXISTS {name}", connection);
        }
    }
}
