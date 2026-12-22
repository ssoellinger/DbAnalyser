using System.Net.Sockets;
using System.Text.RegularExpressions;
using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.IntegrationTests;

/// <summary>
/// Marks a test that requires a live Oracle server.
/// Skipped only when no server is configured or nothing listens on the configured host and port, so wrong
/// credentials or driver problems still fail the test.
/// </summary>
public sealed class OracleFactAttribute : FactAttribute
{
    private static readonly Lazy<string?> SkipReason = new(GetSkipReason);

    public OracleFactAttribute()
    {
        if (SkipReason.Value is { } reason)
            Skip = reason;
    }

    private static string? GetSkipReason()
    {
        var connectionString = new TestFixture().OracleConnectionString;
        if (string.IsNullOrWhiteSpace(connectionString))
            return "No Oracle test server configured. Set OracleConnectionString in testsettings.json or the DBANALYSER_ORACLE_CONNECTION_STRING env var.";

        var dataSource = new OracleConnectionStringBuilder(connectionString).DataSource;

        // Other formats (TNS aliases or descriptors) are not probed; the test just runs.
        var match = Regex.Match(dataSource, @"^(?://)?(?<host>[\w.-]+)(?::(?<port>\d+))?/");
        if (!match.Success)
            return null;

        var host = match.Groups["host"].Value;
        var port = match.Groups["port"].Success ? int.Parse(match.Groups["port"].Value) : 1521;

        try
        {
            using var client = new TcpClient();
            if (client.ConnectAsync(host, port).Wait(TimeSpan.FromSeconds(3)))
                return null;
        }
        catch (AggregateException ex) when (ex.InnerException is SocketException)
        {
        }

        return $"No Oracle server reachable at {host}:{port}. Run 'docker compose up -d --wait oracle', "
            + "or set OracleConnectionString in testsettings.json or the DBANALYSER_ORACLE_CONNECTION_STRING env var.";
    }
}
