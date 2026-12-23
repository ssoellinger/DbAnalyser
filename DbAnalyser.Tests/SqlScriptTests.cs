using DbAnalyser.Providers;

namespace DbAnalyser.Tests;

public class SqlScriptTests
{
    [Theory]
    [InlineData("SELECT * FROM Users")]
    [InlineData("-- insert into x\nselect distinct Name from Users order by Name;")]
    [InlineData("/* a /* nested */ delete */ SELECT 'update; delete' AS [insert] FROM A")]
    [InlineData("WITH a AS (SELECT 1 AS x), b AS (SELECT 2 AS y) SELECT * FROM a, b")]
    [InlineData("SELECT Id FROM A EXCEPT SELECT Id FROM B UNION ALL SELECT Id FROM C")]
    [InlineData("SELECT dbo.fn_Total(Id), (SELECT COUNT(*) FROM B) FROM A WHERE Id IN (SELECT Id FROM C)")]
    public void PlainQueries_MayStopEarly(string sql) => Assert.True(SqlScript.IsPlainQuery(sql, "sqlserver"));

    [Theory]
    [InlineData("SELECT * INTO Backup FROM Orders")]
    [InlineData("WITH x AS (SELECT * FROM A) INSERT INTO B SELECT * FROM x")]
    [InlineData("WITH x AS (SELECT * FROM A) DELETE FROM x")]
    [InlineData("SELECT * FROM A\nUPDATE B SET X = 1")]
    [InlineData("SELECT * FROM A\nSELECT * FROM B")]
    [InlineData("SELECT * FROM A; EXEC p")]
    [InlineData("DECLARE @x int = 1\nINSERT INTO B SELECT * FROM A")]
    [InlineData("SELECT NEXT VALUE FOR s FROM A")]
    [InlineData("EXEC p")]
    [InlineData("INSERT INTO A VALUES (1)")]
    [InlineData("")]
    [InlineData("-- nothing")]
    public void EverythingElse_RunsToItsEnd(string sql) => Assert.False(SqlScript.IsPlainQuery(sql, "sqlserver"));

    [Theory]
    [InlineData("SELECT count(*), lower(name) FROM users WHERE id IN (1, 2)", true)]
    [InlineData("SELECT archive_order(id) FROM orders", false)]
    [InlineData("SELECT \"Archive\"(id) FROM orders", false)]
    [InlineData("SELECT audit.replace(id) FROM orders", false)]
    [InlineData("SELECT nextval('s') FROM orders", false)]
    [InlineData("SELECT E'it\\'s ; delete' FROM users", true)]
    [InlineData("SELECT $a$ it's; delete $a$ FROM users", true)]
    [InlineData("WITH d AS (DELETE FROM a RETURNING *) SELECT * FROM d", false)]
    public void PostgreSqlFunctions_MayWrite(string sql, bool isPlain) => Assert.Equal(isPlain, SqlScript.IsPlainQuery(sql, "postgresql"));

    [Fact]
    public void OracleQuotes_AreText() => Assert.True(SqlScript.IsPlainQuery("SELECT q'[it's; delete]' FROM dual", "oracle"));

    [Theory]
    [InlineData("SELECT 1; DELETE FROM a", true)]
    [InlineData("SELECT ';' -- ; x\n;", false)]
    [InlineData("SELECT $$ ; $$", false)]
    [InlineData("SELECT 1", false)]
    public void SeveralStatements_AreFound(string sql, bool expected) => Assert.Equal(expected, SqlScript.HasSeveralStatements(sql, "postgresql"));
}
