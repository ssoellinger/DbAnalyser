using System.Data;

namespace DbAnalyser.Providers.Oracle;

public class OracleServerQueries : IServerQueries
{
    public async Task<List<string>> EnumerateDatabasesAsync(IDbProvider provider, CancellationToken ct)
    {
        // Oracle "databases" are schemas — list accessible user schemas
        var data = await provider.ExecuteQueryAsync($"""
            SELECT USERNAME
            FROM ALL_USERS
            WHERE USERNAME NOT IN ({OracleCatalogQueries.SystemSchemas})
            ORDER BY USERNAME
            """, ct);

        return data.Rows.Cast<DataRow>().Select(r => r["USERNAME"].ToString()!).ToList();
    }

    public async Task<(DateTime? StartTime, int? UptimeDays)> GetServerUptimeAsync(IDbProvider provider, CancellationToken ct)
    {
        try
        {
            var startTime = await provider.ExecuteScalarAsync("SELECT STARTUP_TIME FROM V$INSTANCE", ct);
            if (startTime is DateTime dt)
            {
                var uptime = (DateTime.UtcNow - dt).Days;
                return (dt, uptime);
            }
        }
        catch
        {
            // V$INSTANCE requires privileges — return null
        }

        return (null, null);
    }
}
