using System.Data.Common;

namespace DbAnalyser.Api.Endpoints;

public static class AnalysisErrors
{
    /// <summary>What the user can act on, such as a missing permission. Everything else is only written to the log.</summary>
    public static string Describe(Exception ex) => ex is DbException
        ? $"Analysis failed: {ex.Message}"
        : "Analysis failed. Please try again.";
}
