using System.Text.Json;
using DbAnalyser.Mcp;
using DbAnalyser.Providers.PostgreSql;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DbAnalyser.IntegrationTests;

/// <summary>Starts the server as its own process and talks to it the way an assistant does.</summary>
public class McpServerTests
{
    private const string Secret = "top-secret-4711";

    private static Task<McpClient> StartAsync(string provider, string connectionString) =>
        McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [typeof(DatabaseTools).Assembly.Location],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                [ConnectionSettings.ProviderVariable] = provider,
                [ConnectionSettings.ConnectionStringVariable] = connectionString
            }
        }));

    private static async Task<string> CallAsync(McpClient client, string tool, object? arguments = null, bool fails = false)
    {
        var values = JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        var result = await client.CallToolAsync(tool, values);
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Assert.True((result.IsError ?? false) == fails, $"{tool}: {text}");
        return text;
    }

    /// <summary>Calls every tool the server offers, so that a new one cannot be forgotten here.</summary>
    private static async Task<Dictionary<string, string>> CallAllAsync(McpClient client, string table, string code)
    {
        var results = new Dictionary<string, string>();
        foreach (var tool in await client.ListToolsAsync())
        {
            Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint, tool.Name);
            results[tool.Name] = await CallAsync(client, tool.Name, tool.Name switch
            {
                "search_objects" => new { text = table, inSourceCode = true, limit = 500 },
                "describe_table" or "profile_table" or "get_dependencies" => new { name = table },
                "get_source_code" => new { name = code },
                "analyze_indexes" => new { table, limit = 500 },
                "find_unused_objects" or "find_quality_issues" => new { limit = 500 },
                _ => null
            });
        }
        return results;
    }

    [PostgresFact]
    public async Task PostgreSql_AllToolsAnswerWithoutTableData()
    {
        var connectionString = new TestFixture().PostgresConnectionString!;
        await using var provider = await new PostgreSqlBundle().Factory.CreateAsync(connectionString, CancellationToken.None);
        var name = $"dba_{Guid.NewGuid():N}"[..14];
        await provider.ExecuteQueryAsync($"""
            CREATE TABLE {name} (id integer PRIMARY KEY, secret text, parent integer REFERENCES {name});
            CREATE INDEX ON {name} (secret);
            CREATE VIEW {name}_v AS SELECT id FROM {name};
            INSERT INTO {name} VALUES (1, '{Secret}', NULL), (2, '{Secret}', 1);
            CREATE FUNCTION {name}_f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN UPDATE {name} SET parent = NULL WHERE id = 0; RETURN NEW; END $$;
            CREATE TRIGGER {name}_r AFTER DELETE ON {name} FOR EACH ROW EXECUTE FUNCTION {name}_f();
            CREATE INDEX {name}_i ON {name} (parent) WHERE parent > 0;
            ANALYZE {name};
            """, CancellationToken.None);
        try
        {
            await using var client = await StartAsync("postgresql", connectionString);
            var results = await CallAllAsync(client, name, $"{name}_v");

            Assert.Equal(11, results.Count);
            Assert.All(results.Values, text => Assert.DoesNotContain(Secret, text));
            Assert.Contains($"\"to\":\"public.{name}\"", results["describe_table"]);
            Assert.Contains($"public.{name}_v", results["get_dependencies"]);
            Assert.Contains($"public.{name}_f", results["get_dependencies"]);
            Assert.Contains($"\"usedBy\":[\"public.{name}_r\"]", await CallAsync(client, "get_dependencies", new { name = $"{name}_f" }));
            Assert.Contains("\"filter\":\"(parent > 0)\"", results["describe_table"]);
            Assert.Contains("Table has 2 rows", await CallAsync(client, "find_unused_objects", new { level = "active", limit = 1000 }));
            Assert.Contains("SELECT", results["get_source_code"]);
            Assert.Contains("\"rows\":2", results["profile_table"]);
            Assert.Contains("\"differentValues\":1", results["profile_table"]);

            Assert.Contains("No table", await CallAsync(client, "profile_table", new { name = "missing" }, fails: true));
        }
        finally
        {
            await provider.ExecuteQueryAsync($"DROP TABLE {name} CASCADE; DROP FUNCTION {name}_f", CancellationToken.None);
        }
    }

    [PostgresFact]
    public async Task WrongPassword_IsReportedWithoutThePassword()
    {
        var connectionString = new Npgsql.NpgsqlConnectionStringBuilder(new TestFixture().PostgresConnectionString!) { Password = Secret };
        await using var client = await StartAsync("postgresql", connectionString.ConnectionString);

        var error = await CallAsync(client, "get_overview", fails: true);

        Assert.Contains("password authentication failed", error);
        Assert.DoesNotContain(Secret, error);
    }

    /// <summary>The Oracle counterpart, which uses its own schema by default.</summary>
    public class Oracle : OracleTestBase
    {
        public override async Task InitializeAsync()
        {
            await ExecuteAsync($"CREATE TABLE {Prefix}_T (ID NUMBER PRIMARY KEY, SECRET VARCHAR2(50))");
            await ExecuteAsync($"INSERT INTO {Prefix}_T VALUES (1, '{Secret}')");
            await ExecuteAsync($"CREATE PROCEDURE {Prefix}_P AS n NUMBER; BEGIN SELECT COUNT(*) INTO n FROM {Prefix}_T; END;");
        }

        [OracleFact]
        public async Task AllToolsAnswerWithoutTableData()
        {
            await using var client = await StartAsync("oracle", ConnectionString);
            var results = await CallAllAsync(client, $"{Prefix}_T", $"{Prefix}_P");

            Assert.All(results.Values, text => Assert.DoesNotContain(Secret, text));
            Assert.Contains($"\"default\":\"{Owner}\"", results["list_databases"]);
            Assert.Contains($"{Owner}.{Prefix}_P", results["get_dependencies"]);
            Assert.Contains($"CREATE OR REPLACE PROCEDURE {Prefix}_P", results["get_source_code"]);
            Assert.Contains("\"rows\":1", results["profile_table"]);
        }
    }
}
