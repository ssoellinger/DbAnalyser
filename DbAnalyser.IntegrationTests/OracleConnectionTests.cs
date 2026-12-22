using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.IntegrationTests;

public class OracleConnectionTests
{
    [OracleFact]
    public async Task CanConnect()
    {
        await using var conn = new OracleConnection(new TestFixture().OracleConnectionString);
        await conn.OpenAsync();
        Assert.NotNull(conn.ServerVersion);

        await using var cmd = new OracleCommand("SELECT 'OK' FROM DUAL", conn);
        var result = await cmd.ExecuteScalarAsync();
        Assert.Equal("OK", result?.ToString());
    }
}
