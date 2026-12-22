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
}
