namespace DbAnalyser.Providers;

public static class SqlName
{
    /// <summary>Quotes a name the way the database expects it.</summary>
    public static string Quote(string name, string providerType) => providerType is "oracle" or "postgresql"
        ? $"\"{name.Replace("\"", "\"\"")}\""
        : $"[{name.Replace("]", "]]")}]";
}
