using DbAnalyser.Providers;

namespace DbAnalyser.Mcp;

/// <summary>The one connection this server offers. It comes from the environment, because other users can read the arguments of a process.</summary>
public record ConnectionSettings(IProviderBundle Bundle, string ConnectionString)
{
    public const string ProviderVariable = "DBANALYSER_MCP_PROVIDER";
    public const string ConnectionStringVariable = "DBANALYSER_MCP_CONNECTION_STRING";

    /// <exception cref="ArgumentException">Something is missing or wrong. The message never contains the connection string.</exception>
    public static ConnectionSettings Read(Func<string, string?> variable, ProviderRegistry registry)
    {
        var connectionString = variable(ConnectionStringVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException($"Set the environment variable {ConnectionStringVariable} to the connection string of the database.");

        var provider = variable(ProviderVariable);
        if (string.IsNullOrWhiteSpace(provider))
            throw new ArgumentException($"Set the environment variable {ProviderVariable} to one of: {string.Join(", ", registry.AvailableProviders)}.");

        IProviderBundle bundle;
        try
        {
            bundle = registry.GetBundle(provider.Trim());
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException($"{ProviderVariable}: {ex.Message}");
        }

        try
        {
            return new ConnectionSettings(bundle, bundle.Factory.NormalizeConnectionString(connectionString));
        }
        catch (Exception)
        {
            // The original message may quote a part of the connection string, such as the password
            throw new ArgumentException($"{ConnectionStringVariable} is not a valid connection string for {bundle.ProviderType}.");
        }
    }

    /// <summary>Without the connection string, so that the password cannot get into a log by accident.</summary>
    public override string ToString() => $"{Bundle.ProviderType} connection";
}
