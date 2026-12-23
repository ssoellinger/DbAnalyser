using System.Security.Cryptography;
using System.Text;

namespace DbAnalyser.Api.Services;

/// <summary>
/// The API runs SQL with the rights of the user, so only the program that started it may use it.
/// Checking where a request comes from is not enough: a website can hide that.
/// </summary>
public sealed class ApiToken(string value)
{
    public const string EnvironmentVariable = "DBANALYSER_API_TOKEN";

    private readonly byte[] _expected = Encoding.UTF8.GetBytes(value);

    public bool Allows(HttpRequest request)
    {
        if (request.Path.Equals("/api/health", StringComparison.OrdinalIgnoreCase)) return true;

        const string scheme = "Bearer ";
        var header = request.Headers.Authorization.ToString();
        var given = header.StartsWith(scheme, StringComparison.Ordinal) ? header[scheme.Length..]
            // A browser cannot add headers to a WebSocket
            : request.Path.StartsWithSegments("/hubs") ? request.Query["access_token"].ToString()
            : "";
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), _expected);
    }
}
