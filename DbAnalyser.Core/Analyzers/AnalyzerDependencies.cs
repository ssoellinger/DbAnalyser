namespace DbAnalyser.Analyzers;

/// <summary>Knows which analyzers need the results of others, and which have already run.</summary>
public static class AnalyzerDependencies
{
    private static readonly Dictionary<string, string[]> Required = new(StringComparer.OrdinalIgnoreCase)
    {
        ["schema"] = [],
        ["profiling"] = ["schema"],
        ["relationships"] = ["schema"],
        ["quality"] = ["schema", "relationships"],
        ["usage"] = ["schema", "relationships"],
        ["indexing"] = ["schema"],
    };

    public static bool IsKnown(string analyzer) => Required.ContainsKey(analyzer);

    /// <summary>The analyzer and everything it needs, in the order to run them.</summary>
    public static List<string> Resolve(string analyzer)
    {
        var order = new List<string>();
        Add(analyzer);
        return order;

        void Add(string name)
        {
            foreach (var required in Required[name])
                Add(required);
            if (!order.Contains(name))
                order.Add(name);
        }
    }

    /// <summary>Like <see cref="Resolve(string)"/>, but without what the result already contains.</summary>
    public static List<string> ResolveMissing(string analyzer, AnalysisResult result) =>
        HasRun(analyzer, result) ? [] : Resolve(analyzer).Where(name => !HasRun(name, result)).ToList();

    public static bool HasRun(string analyzer, AnalysisResult result) => analyzer.ToLowerInvariant() switch
    {
        "schema" => result.Schema is not null,
        "profiling" => result.Profiles is not null,
        "relationships" => result.Relationships is not null,
        "quality" => result.QualityIssues is not null,
        "usage" => result.UsageAnalysis is not null,
        "indexing" => result.IndexRecommendations is not null,
        _ => false
    };
}
