using DbAnalyser.Analyzers;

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
