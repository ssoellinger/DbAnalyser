using System.Text.RegularExpressions;

namespace DbAnalyser.Providers;

/// <summary>
/// Looks into SQL that a user wrote, to decide how it may be run. The SQL itself is never changed:
/// adding a limit to it can cut off what a statement writes.
/// </summary>
public static partial class SqlScript
{
    /// <summary>A word, or a single character such as a bracket. Quoted names are only "\"".</summary>
    private readonly record struct Token(string Text, int Depth);

    /// <summary>
    /// Whether the rest of the result can be thrown away without losing anything but rows to look at.
    /// True only for a single query that surely changes nothing. If in doubt, the statement has to run to its end.
    /// </summary>
    public static bool IsPlainQuery(string sql, string providerType)
    {
        var tokens = Tokenize(sql, providerType);
        while (tokens.Count > 0 && tokens[^1].Text == ";") tokens.RemoveAt(tokens.Count - 1);
        if (tokens.Count == 0 || tokens[0].Text.ToUpperInvariant() is not ("SELECT" or "WITH")) return false;
        if (tokens.Any(t => t.Text == ";" || WritingWords.Contains(t.Text))) return false;

        // SQL Server needs nothing between two statements
        var queries = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Depth != 0 || !tokens[i].Text.Equals("SELECT", StringComparison.OrdinalIgnoreCase)) continue;
            if (i == 0 || !CombiningWords.Contains(tokens[i - 1].Text)) queries++;
        }
        if (queries != 1) return false;

        // Functions of SQL Server cannot change data, those of the others can
        if (providerType == "sqlserver") return true;
        for (var i = 1; i < tokens.Count; i++)
        {
            if (tokens[i].Text != "(") continue;
            var before = tokens[i - 1].Text;
            // One with a schema is made by a user, whatever its name
            if (i > 1 && tokens[i - 2].Text == ".") return false;
            if ((before == "\"" || char.IsLetter(before[0]) || before[0] == '_') && !HarmlessBeforeBracket.Contains(before)) return false;
        }
        return true;
    }

    /// <summary>Whether there is more than one statement, separated by semicolons.</summary>
    public static bool HasSeveralStatements(string sql, string providerType)
    {
        var tokens = Tokenize(sql, providerType);
        var end = tokens.FindIndex(t => t.Text == ";");
        return end >= 0 && tokens.Skip(end).Any(t => t.Text != ";");
    }

    private static List<Token> Tokenize(string sql, string providerType)
    {
        var tokens = new List<Token>();
        var depth = 0;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (sql.AsSpan(i).StartsWith("--"))
            {
                while (i < sql.Length && sql[i] is not ('\n' or '\r')) i++;
                continue;
            }
            if (sql.AsSpan(i).StartsWith("/*"))
            {
                i = EndOfComment(sql, i, nested: providerType != "oracle");
                continue;
            }
            if (c == '\'')
            {
                i = EndOfQuote(sql, i, '\'');
                continue;
            }
            if (c == '"' || (c == '[' && providerType == "sqlserver"))
            {
                i = EndOfQuote(sql, i, c == '[' ? ']' : '"');
                tokens.Add(new Token("\"", depth));
                continue;
            }
            if (c == '$' && providerType == "postgresql" && DollarQuoteRegex().Match(sql, i) is { Success: true } dollar)
            {
                var end = sql.IndexOf(dollar.Value, i + dollar.Length, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + dollar.Length;
                continue;
            }
            if (char.IsLetter(c) || c is '_' or '@' or '#')
            {
                var start = i;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '@' or '#' or '$')) i++;
                var word = sql[start..i];

                // E'it\'s' of PostgreSQL and q'[it's]' of Oracle
                if (i < sql.Length && sql[i] == '\'')
                {
                    if (providerType == "postgresql" && word is "E" or "e")
                    {
                        i = EndOfQuote(sql, i, '\'', backslash: true);
                        continue;
                    }
                    if (providerType == "oracle" && word.ToUpperInvariant() is "Q" or "NQ" && i + 1 < sql.Length)
                    {
                        var close = sql[i + 1] switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', var other => other };
                        var end = sql.IndexOf($"{close}'", i + 2, StringComparison.Ordinal);
                        i = end < 0 ? sql.Length : end + 2;
                        continue;
                    }
                }
                tokens.Add(new Token(word, depth));
                continue;
            }

            if (c == ')') depth--;
            tokens.Add(new Token(c.ToString(), depth));
            if (c == '(') depth++;
            i++;
        }
        return tokens;
    }

    private static int EndOfComment(string sql, int start, bool nested)
    {
        var open = 1;
        var i = start + 2;
        while (i < sql.Length && open > 0)
        {
            if (sql.AsSpan(i).StartsWith("*/")) { open--; i += 2; }
            else if (nested && sql.AsSpan(i).StartsWith("/*")) { open++; i += 2; }
            else i++;
        }
        return i;
    }

    private static int EndOfQuote(string sql, int start, char close, bool backslash = false)
    {
        var i = start + 1;
        while (i < sql.Length)
        {
            if (backslash && sql[i] == '\\') { i += 2; continue; }
            if (sql[i] != close) { i++; continue; }
            if (i + 1 < sql.Length && sql[i + 1] == close) { i += 2; continue; } // doubled, so part of the text
            return i + 1;
        }
        return sql.Length;
    }

    /// <summary>Words of statements that do more than read. A column of this name only makes the query a bit slower.</summary>
    private static readonly HashSet<string> WritingWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "INTO", "INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE", "CREATE", "ALTER", "DROP", "ADD", "GRANT", "REVOKE", "DENY",
        "EXEC", "EXECUTE", "CALL", "DO", "DECLARE", "SET", "IF", "WHILE", "BEGIN", "COMMIT", "ROLLBACK", "SAVE", "RETURN", "GOTO",
        "PRINT", "RAISERROR", "THROW", "WAITFOR", "USE", "GO", "KILL", "DBCC", "BACKUP", "RESTORE", "BULK", "COPY", "ENABLE", "DISABLE",
        "RECONFIGURE", "CHECKPOINT", "SHUTDOWN", "REVERT", "OPEN", "CLOSE", "DEALLOCATE", "SEND", "RECEIVE", "WRITETEXT", "UPDATETEXT",
        "OPENQUERY", "OPENROWSET", "NEXT", "NEXTVAL", "FUNCTION", "PROCEDURE"
    };

    private static readonly HashSet<string> CombiningWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "UNION", "ALL", "EXCEPT", "INTERSECT", "MINUS", "DISTINCT"
    };

    private static readonly HashSet<string> HarmlessBeforeBracket = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "EXISTS", "ANY", "SOME", "ALL", "AS", "ON", "USING", "BY", "HAVING", "JOIN", "LATERAL",
        "UNION", "EXCEPT", "INTERSECT", "MINUS", "MATERIALIZED", "WHEN", "THEN", "ELSE", "CASE", "OVER", "FILTER", "GROUP", "VALUES", "LIKE", "BETWEEN",
        "DISTINCT", "LIMIT", "OFFSET", "FIRST", "ARRAY", "ROW", "SETS", "ROLLUP", "CUBE",
        "COUNT", "SUM", "AVG", "MIN", "MAX", "COALESCE", "NVL", "NVL2", "DECODE", "NULLIF", "GREATEST", "LEAST", "CAST", "EXTRACT",
        "LOWER", "UPPER", "INITCAP", "LENGTH", "SUBSTRING", "SUBSTR", "INSTR", "TRIM", "LTRIM", "RTRIM", "LPAD", "RPAD", "REPLACE", "CONCAT", "POSITION",
        "ROUND", "TRUNC", "ABS", "MOD", "CEIL", "CEILING", "FLOOR", "TO_CHAR", "TO_DATE", "TO_NUMBER", "TO_TIMESTAMP", "DATE_TRUNC", "DATE_PART", "AGE", "NOW",
        "ROW_NUMBER", "RANK", "DENSE_RANK", "LAG", "LEAD", "FIRST_VALUE", "LAST_VALUE", "NTILE", "STRING_AGG", "LISTAGG", "ARRAY_AGG", "GENERATE_SERIES",
        "VARCHAR", "VARCHAR2", "NVARCHAR2", "CHAR", "NUMERIC", "NUMBER", "DECIMAL", "TIMESTAMP"
    };

    [GeneratedRegex(@"\G\$([A-Za-z_]\w*)?\$")]
    private static partial Regex DollarQuoteRegex();
}
