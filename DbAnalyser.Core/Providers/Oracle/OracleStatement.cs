using System.Text.RegularExpressions;

namespace DbAnalyser.Providers.Oracle;

/// <summary>
/// Oracle accepts exactly one statement at a time and without the terminators that SQL*Plus uses.
/// </summary>
public static partial class OracleStatement
{
    /// <summary>
    /// Removes a final "/" line, and the final semicolon unless it belongs to a PL/SQL block.
    /// </summary>
    public static string Normalize(string sql)
    {
        sql = TrailingSlashRegex().Replace(sql.TrimEnd(), "").TrimEnd();
        return PlSqlRegex().IsMatch(sql) ? sql : sql.TrimEnd(';', ' ', '\t', '\r', '\n');
    }

    [GeneratedRegex(@"(^|\n)[ \t]*/$")]
    private static partial Regex TrailingSlashRegex();

    [GeneratedRegex("""
        ^(\s+|--[^\n]*(\n|$)|/\*.*?\*/)*          # leading blanks and comments
        (
            (BEGIN|DECLARE|<<)
          | WITH\s+(FUNCTION|PROCEDURE)\b
          | CREATE\s+(OR\s+REPLACE\s+)?((NON)?EDITIONABLE\s+)?(PROCEDURE|FUNCTION|PACKAGE|TRIGGER|TYPE)\b
        )
        """, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex PlSqlRegex();
}
