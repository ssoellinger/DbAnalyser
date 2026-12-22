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
        Assert.StartsWith("PACKAGE ", package.Definition);
        Assert.Contains("PACKAGE BODY", package.Definition);
        Assert.Contains($"DELETE FROM {Prefix}_T", package.Definition);
        Assert.Contains("CLEAR_ALL", Assert.Single(result.Schema.StoredProcedures, p => p.ProcedureName == $"{Prefix}_P").Definition);
        Assert.Contains("RETURN 1", Assert.Single(result.Schema.Functions, f => f.FunctionName == $"{Prefix}_F").Definition);

        var dependency = Assert.Single(result.Relationships!.Dependencies, d => d.TableName == $"{Prefix}_K");
        Assert.Contains($"{Owner}.{Prefix}_T", dependency.DependsOn);
        Assert.Contains($"{Owner}.{Prefix}_P", dependency.ReferencedBy);
    }
}
