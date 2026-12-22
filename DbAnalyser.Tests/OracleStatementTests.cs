using DbAnalyser.Providers.Oracle;

namespace DbAnalyser.Tests;

public class OracleStatementTests
{
    [Theory]
    [InlineData("SELECT 1 FROM dual;", "SELECT 1 FROM dual")]
    [InlineData("SELECT 4 / 2 FROM dual", "SELECT 4 / 2 FROM dual")]
    [InlineData("UPDATE t SET a = 1;\n/\n", "UPDATE t SET a = 1")]
    [InlineData("BEGIN NULL; END;\r\n/\r\n", "BEGIN NULL; END;")]
    [InlineData("-- note\n/* more */ DECLARE n NUMBER; BEGIN NULL; END;", "-- note\n/* more */ DECLARE n NUMBER; BEGIN NULL; END;")]
    [InlineData("create or replace procedure p as begin null; end;\n/", "create or replace procedure p as begin null; end;")]
    [InlineData("CREATE TABLE t (a NUMBER);", "CREATE TABLE t (a NUMBER)")]
    [InlineData("SELECT begin_date FROM t;", "SELECT begin_date FROM t")]
    [InlineData("/", "")]
    public void Normalize_RemovesSqlPlusTerminators(string input, string expected) =>
        Assert.Equal(expected, OracleStatement.Normalize(input));

    [Theory]
    [InlineData("SELECT 1 FROM dual", "SELECT 1 FROM dual")]
    [InlineData("INSERT INTO t VALUES (1);\nINSERT INTO t VALUES (2);", "INSERT INTO t VALUES (1)|INSERT INTO t VALUES (2)")]
    [InlineData("INSERT INTO t VALUES ('a;b''c');\nCOMMIT;\n-- done;", "INSERT INTO t VALUES ('a;b''c')|COMMIT")]
    [InlineData("SELECT q'[it's; /]' AS \"a;b\" FROM dual /* ; */;SELECT 2 FROM dual", "SELECT q'[it's; /]' AS \"a;b\" FROM dual /* ; */|SELECT 2 FROM dual")]
    [InlineData("CREATE PACKAGE p AS PROCEDURE x; END;\r\n/\r\n\r\nCREATE PACKAGE BODY p AS PROCEDURE x IS BEGIN NULL; END; END;\r\n/",
        "CREATE PACKAGE p AS PROCEDURE x; END;|CREATE PACKAGE BODY p AS PROCEDURE x IS BEGIN NULL; END; END;")]
    [InlineData("CREATE TABLE t (a NUMBER);\nBEGIN p; q; END;\n/\nDROP TABLE t;", "CREATE TABLE t (a NUMBER)|BEGIN p; q; END;|DROP TABLE t")]
    [InlineData("-- first\nBEGIN NULL; -- isn't the end;\nEND;", "-- first\nBEGIN NULL; -- isn't the end;\nEND;")]
    [InlineData("-- nothing\n;\n/", "")]
    public void Split_ReturnsOneStatementAtATime(string script, string expected) =>
        Assert.Equal(expected, string.Join("|", OracleStatement.Split(script)));

    [Fact(Timeout = 10_000)]
    public async Task Split_IsFastForLongScripts()
    {
        var script = string.Concat(Enumerable.Repeat($"{new string(' ', 60)}INSERT INTO t VALUES ('{new string('x', 100)}');\n", 20_000));

        Assert.Equal(20_000, (await Task.Run(() => OracleStatement.Split(script))).Count);
    }
}
