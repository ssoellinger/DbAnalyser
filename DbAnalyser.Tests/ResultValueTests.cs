using DbAnalyser.Providers;

namespace DbAnalyser.Tests;

public class ResultValueTests
{
    [Fact]
    public void ToJson_KeepsBinaryValuesReadable()
    {
        Assert.Equal("0x00FFA1", ResultValue.ToJson(new byte[] { 0, 255, 161 }));
        Assert.Equal("0x", ResultValue.ToJson(Array.Empty<byte>()));
        Assert.Equal(2 + 2 * ResultValue.MaxBinaryBytes, ((string)ResultValue.ToJson(new byte[ResultValue.MaxBinaryBytes])!).Length);
        Assert.Equal($"(binary, {ResultValue.MaxBinaryBytes + 1} bytes)", ResultValue.ToJson(new byte[ResultValue.MaxBinaryBytes + 1]));
    }

    [Fact]
    public void ToJson_WritesDatesAndNulls()
    {
        Assert.Null(ResultValue.ToJson(DBNull.Value));
        Assert.Equal("2026-12-22T10:00:00.0000000", ResultValue.ToJson(new DateTime(2026, 12, 22, 10, 0, 0)));
        Assert.Equal(5, ResultValue.ToJson(5));
    }

    [Fact]
    public void ToJson_SendsNumbersThatJavaScriptWouldRoundAsText()
    {
        Assert.Equal(9007199254740991L, ResultValue.ToJson(9007199254740991L));
        Assert.Equal("9007199254740993", ResultValue.ToJson(9007199254740993L));
        Assert.Equal("-9223372036854775808", ResultValue.ToJson(long.MinValue));
        Assert.Equal(1234567.89m, ResultValue.ToJson(1234567.89m));
        Assert.Equal(1000000000000000000000m, ResultValue.ToJson(1000000000000000000000m)); // one digit
        Assert.Equal("12345678901234567.89", ResultValue.ToJson(12345678901234567.89m));
        Assert.Equal("NaN", ResultValue.ToJson(double.NaN));
    }
}
