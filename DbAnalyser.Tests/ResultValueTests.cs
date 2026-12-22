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
}
