using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using DbAnalyser.Analyzers;
using DbAnalyser.Api.Endpoints;
using DbAnalyser.Api.Hubs;
using DbAnalyser.Api.Services;
using DbAnalyser.Providers;
using DbAnalyser.Providers.PostgreSql;
using DbAnalyser.Providers.Oracle;
using DbAnalyser.Providers.SqlServer;
using Microsoft.AspNetCore.RateLimiting;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // If DBANALYSER_LOG_DIR is set (e.g. by Electron), override the log file path
    var logDir = Environment.GetEnvironmentVariable("DBANALYSER_LOG_DIR");
    builder.Host.UseSerilog((context, services, configuration) =>
    {
        configuration.ReadFrom.Configuration(context.Configuration);
        if (!string.IsNullOrEmpty(logDir))
        {
            var logPath = Path.Combine(logDir, "api-.log");
            configuration.WriteTo.File(
                logPath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 10_485_760,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
        }
    });

    // JSON serialization matching JsonReportGenerator
    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    });

    // SignalR
    builder.Services.AddSignalR().AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    });

    // CORS — allow Vite dev server (localhost:5173) and packaged Electron app (null origin from file://).
    // Any website can send the null origin too, so this protects nothing: that is what ApiToken is for.
    builder.Services.AddCors(options =>
    {
        options.AddDefaultPolicy(policy =>
        {
            policy.SetIsOriginAllowed(origin =>
                      origin == "http://localhost:5173" ||  // Vite dev server
                      origin == "null" ||                   // Electron packaged (file:// origin)
                      origin == "file://")                  // Electron packaged (alternative)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        });
    });

    // Rate limiting
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddFixedWindowLimiter("connect", opt =>
        {
            opt.PermitLimit = 30;
            opt.Window = TimeSpan.FromMinutes(1);
            opt.QueueLimit = 0;
        });
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter("global", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 100,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
    });

    // Provider bundles
    builder.Services.AddSingleton<IProviderBundle, SqlServerBundle>();
    builder.Services.AddSingleton<IProviderBundle, PostgreSqlBundle>();
    builder.Services.AddSingleton<IProviderBundle, OracleBundle>();
    builder.Services.AddSingleton<ProviderRegistry>();

    // Analyzers
    builder.Services.AddSingleton<IAnalyzer, SchemaAnalyzer>();
    builder.Services.AddSingleton<IAnalyzer, DataProfileAnalyzer>();
    builder.Services.AddSingleton<IAnalyzer, RelationshipAnalyzer>();
    builder.Services.AddSingleton<IAnalyzer, QualityAnalyzer>();
    builder.Services.AddSingleton<IAnalyzer, UsageAnalyzer>();
    builder.Services.AddSingleton<IAnalyzer, IndexingAnalyzer>();

    // Session service
    builder.Services.AddSingleton<AnalysisSessionService>();

    var app = builder.Build();

    // Security headers
    app.Use(async (context, next) =>
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        await next();
    });

    app.UseCors();

    var givenToken = Environment.GetEnvironmentVariable(ApiToken.EnvironmentVariable);
    var token = string.IsNullOrWhiteSpace(givenToken) ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) : givenToken;
    if (token != givenToken)
        Console.WriteLine($"Requests need the header \"Authorization: Bearer {token}\". Set {ApiToken.EnvironmentVariable} to choose the token.");
    var apiToken = new ApiToken(token);
    app.Use(async (context, next) =>
    {
        if (apiToken.Allows(context.Request))
        {
            await next();
            return;
        }
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "Not allowed. The API only answers the app that started it." });
    });

    // Without this, an API whose app crashed would stay and keep the port from the next one
    if (args.FirstOrDefault(a => a.StartsWith("--parent=")) is { } parentArg && int.TryParse(parentArg["--parent=".Length..], out var parentId))
        _ = StopWithParentAsync(parentId, app.Lifetime);

    app.UseRateLimiter();

    app.MapHub<AnalysisHub>("/hubs/analysis");
    app.MapAnalysisEndpoints();

    var port = args.FirstOrDefault(a => a.StartsWith("--port="))?.Split('=')[1] ?? "5000";
    Log.Information("Starting DbAnalyser API on port {Port}", port);
    app.Run($"http://localhost:{port}");
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

static async Task StopWithParentAsync(int parentId, IHostApplicationLifetime lifetime)
{
    try
    {
        using var parent = System.Diagnostics.Process.GetProcessById(parentId);
        await parent.WaitForExitAsync();
    }
    catch (ArgumentException)
    {
        // It is gone already
    }
    lifetime.StopApplication();
}
