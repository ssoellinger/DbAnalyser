using DbAnalyser.Analyzers;
using DbAnalyser.Mcp;
using DbAnalyser.Providers;
using DbAnalyser.Providers.Oracle;
using DbAnalyser.Providers.PostgreSql;
using DbAnalyser.Providers.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var registry = new ProviderRegistry([new SqlServerBundle(), new PostgreSqlBundle(), new OracleBundle()]);

ConnectionSettings settings;
try
{
    settings = ConnectionSettings.Read(Environment.GetEnvironmentVariable, registry);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

var builder = Host.CreateEmptyApplicationBuilder(settings: null);

// Standard output belongs to the protocol, so everything else has to go to standard error
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<IAnalyzer, SchemaAnalyzer>();
builder.Services.AddSingleton<IAnalyzer, DataProfileAnalyzer>();
builder.Services.AddSingleton<IAnalyzer, RelationshipAnalyzer>();
builder.Services.AddSingleton<IAnalyzer, QualityAnalyzer>();
builder.Services.AddSingleton<IAnalyzer, UsageAnalyzer>();
builder.Services.AddSingleton<IAnalyzer, IndexingAnalyzer>();
builder.Services.AddSingleton<DatabaseAnalyses>();

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "dbanalyser", Version = typeof(DatabaseTools).Assembly.GetName().Version!.ToString(3) };
        options.ServerInstructions = DatabaseTools.Instructions;
    })
    .WithStdioServerTransport()
    .WithTools<DatabaseTools>();

await builder.Build().RunAsync();
return 0;
