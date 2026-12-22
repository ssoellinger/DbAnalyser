using DbAnalyser.Analyzers;

namespace DbAnalyser.IntegrationTests;

public class OraclePackageTests : OracleTestBase
{
    public override async Task InitializeAsync()
    {
        await ExecuteAsync($"CREATE TABLE {Prefix}_T (ID NUMBER)");
        await ExecuteAsync($"CREATE PACKAGE {Prefix}_K AS PROCEDURE CLEAR_ALL; END;");
        await ExecuteAsync($"CREATE PACKAGE BODY {Prefix}_K AS PROCEDURE CLEAR_ALL IS BEGIN DELETE FROM {Prefix}_T; END; END;");
        await ExecuteAsync($"CREATE PROCEDURE {Prefix}_P AS BEGIN {Prefix}_K.CLEAR_ALL; END;");
        await ExecuteAsync($"CREATE FUNCTION {Prefix}_F RETURN NUMBER AS BEGIN RETURN 1; END;");
    }

    [OracleFact]
    public async Task Packages_AreListedWithSource_AndLinked()
    {
        var result = await AnalyzeAsync(new SchemaAnalyzer(), new RelationshipAnalyzer());

        var package = Assert.Single(result.Schema!.StoredProcedures, p => p.ProcedureName == $"{Prefix}_K");
        Assert.StartsWith("CREATE OR REPLACE PACKAGE ", package.Definition);
        Assert.Contains("\n/\n\nCREATE OR REPLACE PACKAGE BODY", package.Definition.ReplaceLineEndings("\n"));
        Assert.EndsWith("END;\n/", package.Definition);
        Assert.Contains($"DELETE FROM {Prefix}_T", package.Definition);
        Assert.Contains("CLEAR_ALL", Assert.Single(result.Schema.StoredProcedures, p => p.ProcedureName == $"{Prefix}_P").Definition);
        Assert.Contains("RETURN 1", Assert.Single(result.Schema.Functions, f => f.FunctionName == $"{Prefix}_F").Definition);

        var dependency = Assert.Single(result.Relationships!.Dependencies, d => d.TableName == $"{Prefix}_K");
        Assert.Contains($"{Owner}.{Prefix}_T", dependency.DependsOn);
        Assert.Contains($"{Owner}.{Prefix}_P", dependency.ReferencedBy);
    }

    [OracleFact]
    public async Task Triggers_AreListedWithTheirHeader()
    {
        await ExecuteAsync($"CREATE TRIGGER {Prefix}_R BEFORE INSERT ON {Prefix}_T FOR EACH ROW WHEN (NEW.ID > 5) BEGIN NULL; END;");

        var trigger = Assert.Single((await AnalyzeAsync(new SchemaAnalyzer())).Schema!.Triggers, t => t.TriggerName == $"{Prefix}_R");

        Assert.StartsWith($"CREATE OR REPLACE TRIGGER {Prefix}_R BEFORE INSERT ON", trigger.Definition);
        Assert.Contains("WHEN (NEW.ID > 5)", trigger.Definition);
    }

    [OracleFact]
    public async Task IndexesOnExpressions_AreListedWithTheExpression()
    {
        await ExecuteAsync($"CREATE TABLE {Prefix}_X (N NUMBER, T VARCHAR2(20))");
        await ExecuteAsync($"CREATE INDEX {Prefix}_I ON {Prefix}_X (LOWER(T), N DESC, NVL(N, 0))");

        var table = Assert.Single((await AnalyzeAsync(new SchemaAnalyzer())).Schema!.Tables, t => t.TableName == $"{Prefix}_X");

        Assert.Equal(["LOWER(\"T\")", "N DESC", "NVL(\"N\",0)"], Assert.Single(table.Indexes).Columns);
    }
}
