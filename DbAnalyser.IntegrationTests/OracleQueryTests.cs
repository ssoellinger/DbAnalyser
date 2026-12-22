using DbAnalyser.Providers;

namespace DbAnalyser.IntegrationTests;

public class OracleQueryTests : OracleTestBase
{
    public override async Task InitializeAsync()
    {
        await ExecuteAsync($"CREATE TABLE {Prefix}_T (ID NUMBER)");
        await ExecuteAsync($"INSERT INTO {Prefix}_T VALUES (1)");
    }

    [OracleFact]
    public async Task Queries_RunInTheSelectedSchema()
    {
        const string currentSchema = "SELECT SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') FROM dual";
        await using var provider = await Bundle.Factory.CreateAsync(ConnectionString, CancellationToken.None);
        var other = Bundle.Factory.SetDatabase(ConnectionString, "SYSTEM");
        var own = Bundle.Factory.SetDatabase(ConnectionString, Owner);

        Assert.Equal(Owner, provider.DefaultQueryDatabase);
        Assert.Equal("SYSTEM", Value(await provider.ExecuteQueryFullAsync(currentSchema, other)));
        Assert.Equal("SYSTEM", (await provider.ExecuteQueryMultipleAsync(currentSchema, other))[0].Rows[0][0]);

        // Connections are reused, so the schema must not stick
        Assert.Equal(Owner, Value(await provider.ExecuteQueryFullAsync(currentSchema, ConnectionString)));
        Assert.Equal(1m, Convert.ToDecimal(Value(await provider.ExecuteQueryFullAsync($"SELECT ID FROM {Prefix}_T;", own))));
        Assert.Contains($"{Prefix}_T", (await provider.ExecuteQueryFullAsync($"SELECT * FROM {Prefix}_T;", own, showPlan: true)).ExecutionPlan);

        var transaction = await provider.BeginTransactionAsync(other);
        Assert.Equal("SYSTEM", Value(await provider.ExecuteInTransactionAsync(transaction, currentSchema + ";")));
        await provider.RollbackTransactionAsync(transaction);
        Assert.Equal(Owner, Value(await provider.ExecuteQueryFullAsync(currentSchema, own)));
    }

    [OracleFact]
    public async Task Scripts_RunStatementByStatement()
    {
        await using var provider = await Bundle.Factory.CreateAsync(ConnectionString, CancellationToken.None);

        var result = await provider.ExecuteQueryFullAsync($"""
            INSERT INTO {Prefix}_T VALUES (2);
            CREATE OR REPLACE PACKAGE {Prefix}_K AS PROCEDURE X; END;
            /
            CREATE OR REPLACE PACKAGE BODY {Prefix}_K AS PROCEDURE X IS BEGIN NULL; END; END;
            /
            SELECT COUNT(*) FROM {Prefix}_T;
            SELECT STATUS FROM USER_OBJECTS WHERE OBJECT_NAME = '{Prefix}_K' AND OBJECT_TYPE = 'PACKAGE BODY';
            """, ConnectionString);

        Assert.Equal(["2", "VALID"], result.ResultSets.Where(t => t.Columns.Count > 0).Select(t => t.Rows[0][0].ToString()));

        var block = await provider.ExecuteQueryFullAsync("""
            DECLARE a SYS_REFCURSOR; b SYS_REFCURSOR;
            BEGIN
                OPEN a FOR SELECT 1 FROM dual; DBMS_SQL.RETURN_RESULT(a);
                OPEN b FOR SELECT 2 FROM dual; DBMS_SQL.RETURN_RESULT(b);
            END;
            """, ConnectionString);
        Assert.Equal(["1", "2"], block.ResultSets.Where(t => t.Columns.Count > 0).Select(t => t.Rows[0][0].ToString()));

        var transaction = await provider.BeginTransactionAsync(ConnectionString);
        await provider.ExecuteInTransactionAsync(transaction, $"DELETE FROM {Prefix}_T; DELETE FROM {Prefix}_T;");
        await provider.RollbackTransactionAsync(transaction);
        Assert.Equal(2m, Convert.ToDecimal(Value(await provider.ExecuteQueryFullAsync($"SELECT COUNT(*) FROM {Prefix}_T", ConnectionString))));
    }

    [OracleFact]
    public async Task Scripts_SayWhereTheyFailed_AndWhatDidNotCompile()
    {
        await using var provider = await Bundle.Factory.CreateAsync(ConnectionString, CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ExecuteQueryFullAsync(
            $"INSERT INTO {Prefix}_T VALUES (3); INSERT INTO {Prefix}_NONE VALUES (1); INSERT INTO {Prefix}_T VALUES (4);", ConnectionString));
        Assert.StartsWith("Statement 2 of 3 failed", error.Message);
        Assert.Contains("ORA-00942", error.Message);

        var result = await provider.ExecuteQueryFullAsync($"CREATE PROCEDURE {Prefix}_P AS BEGIN MISSING_THING; END;", ConnectionString);
        Assert.Contains(result.Messages, m => m.Contains($"{Prefix}_P was created, but has errors") && m.Contains("MISSING_THING"));
    }

    [OracleFact]
    public async Task Scripts_MayCreateAProgramBeforeTheOneItNeeds()
    {
        await using var provider = await Bundle.Factory.CreateAsync(ConnectionString, CancellationToken.None);

        var result = await provider.ExecuteQueryFullAsync($"""
            CREATE OR REPLACE PACKAGE {Prefix}_A AS PROCEDURE X; END;
            /
            CREATE OR REPLACE PACKAGE BODY {Prefix}_A AS PROCEDURE X IS BEGIN {Prefix}_B; END; END;
            /
            CREATE OR REPLACE PROCEDURE {Prefix}_B AS BEGIN {Prefix}_C; END;
            /
            CREATE OR REPLACE PROCEDURE {Prefix}_C AS BEGIN NULL; END;
            /
            CREATE OR REPLACE PROCEDURE {Prefix}_D AS BEGIN MISSING_THING; END;
            /
            """, ConnectionString);

        var message = Assert.Single(result.Messages, m => m.Contains("has errors"));
        Assert.StartsWith($"PROCEDURE {Prefix}_D ", message);
        Assert.Equal("1", Value(await provider.ExecuteQueryFullAsync(
            $"SELECT COUNT(*) FROM USER_OBJECTS WHERE OBJECT_NAME LIKE '{Prefix}%' AND OBJECT_TYPE <> 'TABLE' AND STATUS = 'INVALID'", ConnectionString))!.ToString());
    }

    [OracleFact]
    public async Task ShowStats_ReportsWhatTheStatementRead()
    {
        await ExecuteAsync($"INSERT INTO {Prefix}_T SELECT LEVEL FROM dual CONNECT BY LEVEL <= 5000");
        await using var provider = await Bundle.Factory.CreateAsync(ConnectionString, CancellationToken.None);

        var result = await provider.ExecuteQueryFullAsync($"SELECT /*+ FULL(t) */ COUNT(*) FROM {Prefix}_T t", ConnectionString, showStats: true);

        Assert.Equal(5001m, Convert.ToDecimal(Value(result)));
        if (result.Messages.Any(m => m.StartsWith("IO statistics are not available")))
            return; // a user without access gets the reason instead
        long Read(string name) => long.Parse(result.Messages.Single(m => m.StartsWith($"IO: {name} = ")).Split(" = ")[1]);
        Assert.InRange(Read("session logical reads"), 5, 2000);
        Assert.InRange(Read("table scan rows gotten"), 5001, 20000);
    }

    [OracleFact]
    public async Task PlSqlBlock_WithSqlPlusTerminator_Runs()
    {
        await using var provider = await Bundle.Factory.CreateAsync(ConnectionString, CancellationToken.None);

        await provider.ExecuteQueryFullAsync($"BEGIN UPDATE {Prefix}_T SET ID = 2; END;\n/\n", ConnectionString);
        await provider.ExecuteQueryFullAsync($"UPDATE {Prefix}_T SET ID = ID + 1;", ConnectionString);

        Assert.Equal(3m, Convert.ToDecimal(Value(await provider.ExecuteQueryFullAsync($"SELECT ID FROM {Prefix}_T", ConnectionString))));
    }

    private static object Value(QueryExecutionResult result) => result.ResultSets[0].Rows[0][0];
}
