using System.Text;
using System.Text.RegularExpressions;
using DbAnalyser.Models.Schema;

namespace DbAnalyser.Analyzers;

/// <summary>Another object that is used in SQL.</summary>
/// <param name="Database">Only set for an object of another database.</param>
internal readonly record struct SqlReference(string Schema, string Name, string Type, string? Database, string Via);

/// <summary>
/// Finds the tables and programs that the source code of an object uses. This is no parser: it looks for the words
/// before a name, also in texts that are run as SQL, but not in comments.
/// </summary>
internal sealed partial class SqlReferences
{
    private readonly string _currentDatabase;
    private readonly string _providerType;
    private readonly Dictionary<string, List<SqlReference>> _byFullName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<SqlReference>> _byName = new(StringComparer.OrdinalIgnoreCase);

    public SqlReferences(DatabaseSchema schema, string providerType)
    {
        _currentDatabase = schema.DatabaseName;
        _providerType = providerType;
        foreach (var t in schema.Tables) Add(t.SchemaName, t.TableName, "Table");
        foreach (var v in schema.Views) Add(v.SchemaName, v.ViewName, "View");
        foreach (var p in schema.StoredProcedures) Add(p.SchemaName, p.ProcedureName, "Procedure");
        foreach (var f in schema.Functions) Add(f.SchemaName, f.FunctionName, "Function");
        foreach (var s in schema.Synonyms) Add(s.SchemaName, s.SynonymName, "Synonym");
    }

    private void Add(string schema, string name, string type)
    {
        var reference = new SqlReference(schema, name, type, null, "");
        foreach (var (lookup, key) in new[] { (_byFullName, $"{schema}.{name}"), (_byName, name) })
        {
            if (!lookup.TryGetValue(key, out var list)) lookup[key] = list = [];
            list.Add(reference);
        }
    }

    /// <param name="ownSchema">The schema of the object with this SQL. A name without a schema is searched there first.</param>
    /// <param name="isPlSqlBlock">A block calls a procedure just by its name.</param>
    public IEnumerable<SqlReference> Find(string? sql, string? ownSchema, bool isPlSqlBlock = false)
    {
        if (string.IsNullOrWhiteSpace(sql)) return [];

        var found = new HashSet<SqlReference>();
        var (code, texts) = SplitTexts(sql, _providerType == "postgresql");
        Collect(code, "");
        if (isPlSqlBlock) CollectPlSqlCalls(code, ownSchema, found);
        else if (_providerType == "postgresql") CollectCalls(code, ownSchema, found);

        foreach (var text in texts)
            if (text.Length > 10) // shorter ones are no SQL
                Collect(SplitTexts(text, _providerType == "postgresql").Code, " (dynamic)");
        return found;

        void Collect(string text, string suffix)
        {
            foreach (Match match in SourceRegex().Matches(text))
            {
                AddObject(match.Groups[1].Value, $"SQL: FROM/JOIN{suffix}");
                for (var next = NextSourceRegex().Match(text, match.Index + match.Length); next.Success;
                     next = NextSourceRegex().Match(text, next.Index + next.Length))
                    AddObject(next.Groups[1].Value, $"SQL: FROM/JOIN{suffix}");
            }
            // A message such as 'Could not delete orders' is no SQL
            if (suffix.Length == 0 || SqlStartRegex().IsMatch(text))
                foreach (Match match in ChangeRegex().Matches(text))
                    AddObject(match.Groups[1].Value, $"SQL: INSERT/UPDATE/DELETE{suffix}");
            foreach (Match match in ExecRegex().Matches(text))
                if (Resolve(Clean(match.Groups[1].Value), ownSchema, IsProgram) is { } program)
                    found.Add(program with { Via = $"SQL: EXEC{suffix}" });
        }

        void AddObject(string reference, string via)
        {
            var parts = Parts(reference);
            if (parts.Length >= 4 || (parts.Length == 3 && !string.Equals(parts[0], _currentDatabase, StringComparison.OrdinalIgnoreCase)))
                found.Add(new SqlReference(parts[^2], parts[^1], "External", parts[^3], via));
            else if (Resolve(string.Join('.', parts.TakeLast(2)), ownSchema, type => type != "Procedure") is { } known)
                found.Add(known with { Via = via });
        }
    }

    private static bool IsProgram(string type) => type is "Procedure" or "Function" or "Synonym";

    private SqlReference? Resolve(string name, string? ownSchema, Func<string, bool> isWanted)
    {
        return First(_byFullName, name)
            ?? (ownSchema is null ? null : First(_byFullName, $"{ownSchema}.{name}"))
            ?? First(_byFullName, $"{(_providerType == "postgresql" ? "public" : "dbo")}.{name}")
            // Anywhere else only if it is clear which one is meant
            ?? (_byName.TryGetValue(name, out var all) && all.Where(r => isWanted(r.Type)).ToList() is [var single] ? single : null);

        SqlReference? First(Dictionary<string, List<SqlReference>> lookup, string key)
        {
            if (!lookup.TryGetValue(key, out var list)) return null;
            foreach (var reference in list)
                if (isWanted(reference.Type)) return reference;
            return null;
        }
    }

    private void CollectCalls(string code, string? ownSchema, HashSet<SqlReference> found)
    {
        foreach (Match match in CallRegex().Matches(code))
            if (Resolve(Clean(match.Groups[1].Value), ownSchema, type => type is "Procedure" or "Function") is { } program)
                found.Add(program with { Via = "SQL: call" });
    }

    /// <summary>The name may be part of a package or qualified by a schema.</summary>
    private void CollectPlSqlCalls(string code, string? ownSchema, HashSet<SqlReference> found)
    {
        foreach (Match match in PlSqlNameRegex().Matches(code))
        {
            var parts = match.Value.Replace("\"", "").Split('.');
            // Longest first: SCHEMA.PACKAGE.MEMBER, then PACKAGE.MEMBER, then PACKAGE
            for (var length = parts.Length; length > 0; length--)
            {
                if (Resolve(string.Join('.', parts.Take(length)), ownSchema, _ => true) is not { } known) continue;
                if (known.Type is "Procedure" or "Function")
                    found.Add(known with { Via = "SQL: PL/SQL call" });
                break;
            }
        }
    }

    private static string Clean(string reference) => string.Join('.', Parts(reference));

    private static string[] Parts(string reference) => NamePartRegex().Matches(reference)
        .Select(m => m.Value switch
        {
            "" => "dbo", // Database..Table
            ['[', .. var name, ']'] => name.Replace("]]", "]"),
            ['"', .. var name, '"'] => name.Replace("\"\"", "\""),
            var name => name
        }).ToArray();

    /// <summary>Separates the code from the texts in it and leaves out comments.</summary>
    internal static (string Code, List<string> Texts) SplitTexts(string sql, bool isPostgreSql = false)
    {
        var code = new StringBuilder(sql.Length);
        var texts = new List<string>();
        for (var i = 0; i < sql.Length;)
        {
            var c = sql[i];
            if (sql.AsSpan(i).StartsWith("--"))
            {
                while (i < sql.Length && sql[i] is not ('\n' or '\r')) i++;
            }
            else if (sql.AsSpan(i).StartsWith("/*"))
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
                code.Append(' ');
            }
            else if (c is '\'' or '"' or '[')
            {
                var close = c == '[' ? ']' : c;
                // Only E'it\'s' has escapes
                var hasEscapes = isPostgreSql && c == '\'' && i > 0 && sql[i - 1] is ('E' or 'e')
                    && (i == 1 || !(char.IsLetterOrDigit(sql[i - 2]) || sql[i - 2] is '_' or '$'));
                var end = i + 1;
                while (end < sql.Length && (sql[end] != close || (end + 1 < sql.Length && sql[end + 1] == close)))
                    end += sql[end] == close || (hasEscapes && sql[end] == '\\') ? 2 : 1;
                end = Math.Min(end, sql.Length);
                if (c == '\'')
                {
                    texts.Add(sql[(i + 1)..end].Replace("''", "'"));
                    code.Append("''");
                }
                else
                {
                    code.Append(sql, i, Math.Min(end + 1, sql.Length) - i);
                }
                i = end + 1;
            }
            else
            {
                code.Append(c);
                i++;
            }
        }
        return (code.ToString(), texts);
    }

    /// <summary>A text with the start of a statement or, when it is put together from several texts, with the next part of one.</summary>
    [GeneratedRegex(@"^[\s;(]*(?:SELECT|INSERT|UPDATE|DELETE|MERGE|TRUNCATE|WITH|EXEC|EXECUTE|DECLARE|SET|IF|BEGIN|END|CREATE|ALTER|DROP|FROM|JOIN|WHERE|USE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SqlStartRegex();

    private const string Name = """(?:\[(?:[^\]]|\]\])+\]|"(?:[^"]|"")+"|[\w$#@]+)""";
    private const string FullName = $@"{Name}(?:\s*\.\s*{Name}|\s*\.(?=\s*\.)){{0,3}}";

    [GeneratedRegex($@"\b(?:FROM|JOIN|APPLY)\s+(?:ONLY\s+)?({FullName})", RegexOptions.IgnoreCase)]
    private static partial Regex SourceRegex();

    /// <summary>The others in FROM A x, B y</summary>
    [GeneratedRegex($@"\G(?:\s+(?:AS\s+)?\w+)?\s*,\s*({FullName})", RegexOptions.IgnoreCase)]
    private static partial Regex NextSourceRegex();

    [GeneratedRegex($@"\b(?:INSERT(?:\s+INTO)?|UPDATE(?:\s+ONLY)?|DELETE(?:\s+FROM)?(?:\s+ONLY)?|MERGE(?:\s+INTO)?|TRUNCATE(?:\s+TABLE)?)\s+({FullName})", RegexOptions.IgnoreCase)]
    private static partial Regex ChangeRegex();

    [GeneratedRegex($@"\bEXEC(?:UTE)?\s+(?:@\w+\s*=\s*)?({FullName})", RegexOptions.IgnoreCase)]
    private static partial Regex ExecRegex();

    [GeneratedRegex($@"(?<![\w"".])({FullName})\s*\(")]
    private static partial Regex CallRegex();

    [GeneratedRegex("""(?<![\w$#".])("[^"]+"|[A-Za-z][\w$#]*)(\.("[^"]+"|[A-Za-z][\w$#]*))*""")]
    private static partial Regex PlSqlNameRegex();

    [GeneratedRegex($@"{Name}|(?<=\.\s*)(?=\s*\.)")]
    private static partial Regex NamePartRegex();
}
