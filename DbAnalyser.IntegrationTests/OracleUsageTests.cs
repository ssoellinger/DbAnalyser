using DbAnalyser.Analyzers;
using DbAnalyser.Models.Usage;
using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.IntegrationTests;

public class OracleUsageTests : OracleTestBase
{
    public override async Task InitializeAsync()
    {
        await ExecuteAsync($"CREATE TABLE {Prefix}_T (ID NUMBER)");
        await ExecuteAsync($"CREATE TABLE {Prefix}_N (ID NUMBER)");
        await ExecuteAsync($"CREATE VIEW {Prefix}_V AS SELECT ID FROM {Prefix}_T");
        await ExecuteAsync($"CREATE PACKAGE {Prefix}_K AS PROCEDURE RUN; END;");
        await ExecuteAsync($"CREATE PACKAGE BODY {Prefix}_K AS PROCEDURE RUN IS BEGIN NULL; END; END;");
        await ExecuteAsync($"CREATE FUNCTION {Prefix}_F RETURN NUMBER AS BEGIN RETURN 1; END;");

        // Statements of this program are ignored, so these must look like they come from another one
        await ExecuteAsync($"""
            DECLARE
                n NUMBER;
                own_module VARCHAR2(64) := SYS_CONTEXT('USERENV', 'MODULE');
            BEGIN
                DBMS_APPLICATION_INFO.SET_MODULE('SHOP', NULL);
                EXECUTE IMMEDIATE 'SELECT COUNT(*) FROM {Prefix}_V' INTO n;
                EXECUTE IMMEDIATE 'BEGIN {Prefix}_K.RUN; END;';
                EXECUTE IMMEDIATE 'BEGIN :1 := {Prefix}_F; END;' USING OUT n;
                DBMS_APPLICATION_INFO.SET_MODULE(own_module, NULL); -- the connection is reused
            END;
            """);
        await ExecuteAsync($"DELETE FROM {Prefix}_N");
    }

    [OracleFact]
    public async Task Usage_ComesFromExecutedStatements_AndNothingIsCalledUnused()
    {
        var usage = (await AnalyzeAsync(new SchemaAnalyzer(), new RelationshipAnalyzer(), new UsageAnalyzer())).UsageAnalysis!;

        var levels = usage.Objects.Where(o => o.ObjectName.Contains(Prefix))
            .ToDictionary(o => o.ObjectName[^1], o => (o.ObjectType, o.UsageLevel));
        Assert.DoesNotContain(usage.Objects, o => o.UsageLevel == UsageLevel.Unused);
        Assert.Equal(("Table", UsageLevel.Unknown), levels['N']);

        if (await CanReadStatisticsAsync())
        {
            Assert.Contains("still remembers", usage.Notice);
            foreach (var (name, type) in new[] { ('T', "Table"), ('V', "View"), ('K', "Procedure"), ('F', "Function") })
                Assert.Contains(usage.Objects, o => o.ObjectName == $"{Owner}.{Prefix}_{name}" && o.ObjectType == type
                    && o.Evidence.Any(e => e.Contains(" times")));
        }
        else
        {
            Assert.Contains("may not read", usage.Notice);
        }
    }

    private async Task<bool> CanReadStatisticsAsync()
    {
        try { await ExecuteAsync("SELECT 1 FROM V$SQLAREA WHERE ROWNUM = 1"); return true; }
        catch (OracleException ex) when (ex.Number == 942) { return false; }
    }
}
