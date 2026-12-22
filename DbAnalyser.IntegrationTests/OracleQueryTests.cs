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
