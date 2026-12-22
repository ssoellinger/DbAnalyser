namespace DbAnalyser.Providers;

/// <summary>Turns the values of a query result into something JSON can carry without losing information.</summary>
public static class ResultValue
{
    /// <summary>Larger values, such as images, would make the result too big for the table. SQL Server has the same limit for varbinary(n).</summary>
    public const int MaxBinaryBytes = 8000;

    public static object? ToJson(object? value) => value switch
    {
        null or DBNull => null,
        byte[] { Length: > MaxBinaryBytes } bytes => $"(binary, {bytes.Length} bytes)",
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        DateTime date => date.ToString("O"),
        DateTimeOffset date => date.ToString("O"),
        _ => value
    };
}
