namespace DbAnalyser.Providers.Oracle;

/// <summary>
/// Oracle has no database to select in a connection string, so the schema to analyze is carried
/// as a private prefix that is removed before the string reaches the driver.
/// </summary>
public static class OracleSchemaScope
{
    private const string Prefix = "DbAnalyser Schema=";

    public static string Apply(string connectionString, string? schema)
    {
        var plain = Parse(connectionString).ConnectionString;
        return string.IsNullOrEmpty(schema) ? plain : $"{Prefix}{Uri.EscapeDataString(schema)};{plain}";
    }

    public static (string ConnectionString, string? Schema) Parse(string connectionString)
    {
        if (!connectionString.StartsWith(Prefix, StringComparison.Ordinal))
            return (connectionString, null);

        var end = connectionString.IndexOf(';');
        return (connectionString[(end + 1)..], Uri.UnescapeDataString(connectionString[Prefix.Length..end]));
    }
}
