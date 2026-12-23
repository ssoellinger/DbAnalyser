using System.Globalization;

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
        long number when number is > MaxExactInteger or < -MaxExactInteger => number.ToString(CultureInfo.InvariantCulture),
        ulong number when number > MaxExactInteger => number.ToString(CultureInfo.InvariantCulture),
        decimal number when !FitsJsonNumber(number) => number.ToString(CultureInfo.InvariantCulture),
        double number when !double.IsFinite(number) => number.ToString(CultureInfo.InvariantCulture),
        float number when !float.IsFinite(number) => number.ToString(CultureInfo.InvariantCulture),
        _ => value
    };

    /// <summary>JavaScript rounds larger numbers, so they are sent as text.</summary>
    private const long MaxExactInteger = 9_007_199_254_740_991;

    private static bool FitsJsonNumber(decimal number)
    {
        const int exactDigits = 15;
        var digits = Math.Abs(number).ToString(CultureInfo.InvariantCulture).Replace(".", "").Trim('0');
        return digits.Length <= exactDigits;
    }
}
