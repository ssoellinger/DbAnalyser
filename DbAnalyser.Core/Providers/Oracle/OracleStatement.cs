using System.Text.RegularExpressions;

namespace DbAnalyser.Providers.Oracle;

/// <summary>A program such as PROCEDURE or PACKAGE BODY. Without owner it belongs to the current schema.</summary>
public record CreatedProgram(string Type, string? Owner, string Name);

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

    /// <summary>
    /// Splits a script the way SQL*Plus does: a statement ends at a semicolon, a PL/SQL block only at a line with "/".
    /// </summary>
    public static List<string> Split(string script)
    {
        var statements = new List<string>();
        var start = 0;
        var isPlSql = PlSqlRegex().IsMatch(script);

        void EndAt(int end, int next)
        {
            var statement = Normalize(script[start..end]).Trim();
            if (CommentRegex().Replace(statement, "").Trim(' ', '\t', '\r', '\n', ';').Length > 0)
                statements.Add(statement);
            start = next;
            isPlSql = PlSqlRegex().IsMatch(script, start);
        }

        foreach (Match token in TokenRegex().Matches(script))
        {
            if (token.Groups["slash"].Success || (token.Value == ";" && !isPlSql))
                EndAt(token.Index, token.Index + token.Length);
        }
        EndAt(script.Length, script.Length);

        return statements;
    }

    /// <summary>Type, owner and name of the program that the statement creates, or null.</summary>
    public static CreatedProgram? FindCreatedProgram(string statement)
    {
        var match = CreatedProgramRegex().Match(CommentRegex().Replace(statement, " "));
        if (!match.Success) return null;

        static string Name(string text) => text.StartsWith('"') ? text.Trim('"') : text.ToUpperInvariant();
        return new CreatedProgram(WhitespaceRegex().Replace(match.Groups["type"].Value.ToUpperInvariant(), " "),
            match.Groups["owner"].Success ? Name(match.Groups["owner"].Value) : null,
            Name(match.Groups["name"].Value));
    }

    // Texts, names and comments are matched as a whole, so that a semicolon or slash inside them does not count
    [GeneratedRegex("""
        --[^\n]*
        | /\*.*?\*/
        | (?<!\w)n?q'(\[.*?\]|\{.*?\}|\(.*?\)|<.*?>|(?<quote>[^\s\[{(<]).*?\k<quote>)'
        | '[^']*'
        | "[^"]*"
        | (?<slash>^[ \t]*/[ \t\r]*$)
        | ;
        """, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Multiline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CommentRegex();

    [GeneratedRegex("""
        ^\s*CREATE\s+(OR\s+REPLACE\s+)?((NON)?EDITIONABLE\s+)?
        (?<type>PROCEDURE|FUNCTION|PACKAGE\s+BODY|PACKAGE|TRIGGER|TYPE\s+BODY|TYPE)\s+
        ((?<owner>"[^"]+"|[\w$\#]+)\s*\.\s*)?(?<name>"[^"]+"|[\w$\#]+)
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex CreatedProgramRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"(^|\n)[ \t]*/$")]
    private static partial Regex TrailingSlashRegex();

    [GeneratedRegex("""
        \G(?>\s+|--[^\n]*|/\*.*?\*/)*           # leading blanks and comments; atomic, or many blanks take forever
        (
            (BEGIN|DECLARE|<<)
          | WITH\s+(FUNCTION|PROCEDURE)\b
          | CREATE\s+(OR\s+REPLACE\s+)?((NON)?EDITIONABLE\s+)?(PROCEDURE|FUNCTION|PACKAGE|TRIGGER|TYPE)\b
        )
        """, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex PlSqlRegex();
}
