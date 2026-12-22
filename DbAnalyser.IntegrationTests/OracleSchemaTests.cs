using DbAnalyser.Analyzers;
using DbAnalyser.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;

namespace DbAnalyser.IntegrationTests;

public class OracleSchemaTests : OracleTestBase
{
    public override async Task InitializeAsync()
    {
        await ExecuteAsync($"""
            CREATE TABLE {Prefix}_T (
                ID NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                NAME VARCHAR2(20) DEFAULT 'x',
                NAME_UPPER VARCHAR2(20) GENERATED ALWAYS AS (UPPER(NAME)) VIRTUAL)
            """);
    }

    [OracleFact]
    public async Task MaterializedViews_AreViewsWithTheirQuery()
    {
        // Needs a privilege that a normal user may not have
        try { await ExecuteAsync($"CREATE MATERIALIZED VIEW {Prefix}_M AS SELECT NAME, COUNT(*) N FROM {Prefix}_T GROUP BY NAME"); }
        catch (OracleException ex) when (ex.Number == 1031) { return; }
        await ExecuteAsync($"CREATE VIEW {Prefix}_V AS SELECT N FROM {Prefix}_M");

        var result = await AnalyzeAsync(new SchemaAnalyzer(), new RelationshipAnalyzer());

        Assert.DoesNotContain(result.Schema!.Tables, t => t.TableName == $"{Prefix}_M");
        var view = Assert.Single(result.Schema.Views, v => v.ViewName == $"{Prefix}_M");
        Assert.Equal(["NAME", "N"], view.Columns.Select(c => c.Name));
        Assert.StartsWith("CREATE MATERIALIZED VIEW", view.Definition);
        Assert.Contains("GROUP BY NAME", view.Definition);

        Assert.Contains(result.Relationships!.ViewDependencies, d => d.FromName == $"{Prefix}_M" && d.FromType == "View" && d.ToName == $"{Prefix}_T");
        Assert.Contains(result.Relationships.ViewDependencies, d => d.FromName == $"{Prefix}_V" && d.ToType == "View" && d.ToName == $"{Prefix}_M");
    }

    [OracleFact]
    public async Task Types_AreListedWithSource()
    {
        await ExecuteAsync($"CREATE TYPE {Prefix}_O AS OBJECT (STREET VARCHAR2(50), MEMBER FUNCTION SHORT RETURN VARCHAR2)");
        await ExecuteAsync($"CREATE TYPE BODY {Prefix}_O AS MEMBER FUNCTION SHORT RETURN VARCHAR2 IS BEGIN RETURN STREET; END; END;");
        await ExecuteAsync($"CREATE TYPE {Prefix}_L AS TABLE OF {Prefix}_O");
        await ExecuteAsync($"CREATE TYPE {Prefix}_A AS VARRAY(5) OF VARCHAR2(10)");

        var types = (await AnalyzeAsync(new SchemaAnalyzer())).Schema!.UserDefinedTypes
            .Where(t => t.TypeName.StartsWith(Prefix)).ToDictionary(t => t.TypeName[^1]);

        Assert.Equal("object", types['O'].BaseType);
        Assert.Contains("STREET VARCHAR2(50)", types['O'].Definition);
        Assert.Contains("RETURN STREET", types['O'].Definition);
        Assert.Equal(($"table of {Owner}.{Prefix}_O", true), (types['L'].BaseType, types['L'].IsTableType));
        Assert.Equal(("varray(5) of VARCHAR2", 10), (types['A'].BaseType, types['A'].MaxLength));
    }

    [OracleFact]
    public async Task Jobs_AreListedAndLinkedToWhatTheyRun()
    {
        await ExecuteAsync($"CREATE PROCEDURE {Prefix}_P AS BEGIN NULL; END;");
        try
        {
            await ExecuteAsync($"BEGIN DBMS_SCHEDULER.CREATE_JOB('{Prefix}_J', 'STORED_PROCEDURE', '{Prefix}_P', repeat_interval => 'FREQ=YEARLY;BYDATE=0101', comments => 'It''s yearly'); END;");
        }
        catch (OracleException ex) when (ex.Number == 27486) { return; } // needs a privilege that a normal user may not have

        await ExecuteAsync($"BEGIN DBMS_SCHEDULER.CREATE_JOB('{Prefix}_B', 'PLSQL_BLOCK', 'BEGIN {Owner}.{Prefix}_P(); END;', start_date => TIMESTAMP '2090-01-02 03:04:05 +01:00'); END;");

        var result = await AnalyzeAsync(new SchemaAnalyzer(), new RelationshipAnalyzer());

        var job = Assert.Single(result.Schema!.Jobs, j => j.JobName == $"{Prefix}_J");
        Assert.Equal(("It's yearly", false, "FREQ=YEARLY;BYDATE=0101"), (job.Description, job.IsEnabled, job.ScheduleDescription));
        Assert.Equal($"{Prefix}_P", Assert.Single(job.Steps).Command);
        foreach (var name in new[] { "J", "B" })
            Assert.Contains(result.Relationships!.ViewDependencies, d => d.FromName == $"{Prefix}_{name}" && d.ToName == $"{Prefix}_P");

        // The generated script must recreate the job
        foreach (var name in new[] { $"{Prefix}_J", $"{Prefix}_B" })
        {
            var definition = result.Schema.Jobs.Single(j => j.JobName == name).Definition!;
            await ExecuteAsync($"BEGIN DBMS_SCHEDULER.DROP_JOB('{name}'); END;");
            await ExecuteAsync(OracleStatement.Normalize(definition));
            var recreated = (await AnalyzeAsync(new SchemaAnalyzer())).Schema!.Jobs.Single(j => j.JobName == name);
            Assert.Equal(definition, recreated.Definition);
        }
    }

    [OracleFact]
    public async Task Columns_ShowIdentityAndComputed()
    {
        var schema = (await AnalyzeAsync(new SchemaAnalyzer())).Schema!;

        var columns = Assert.Single(schema.Tables, t => t.TableName == $"{Prefix}_T").Columns;
        Assert.Equal(
            [("ID", true, false), ("NAME", false, false), ("NAME_UPPER", false, true)],
            columns.Select(c => (c.Name, c.IsIdentity, c.IsComputed)));
        Assert.Equal("UPPER(\"NAME\")", columns[2].DefaultValue);
        // Oracle creates a sequence for the identity column, which is not the user's own
        Assert.DoesNotContain(schema.Sequences, s => s.SequenceName.StartsWith("ISEQ$$"));
    }
}
