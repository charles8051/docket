namespace Docket.Core;

/// <summary>What a check prints: which errors are new, and how a new one is annotated on GitHub. Pure.</summary>
public static class Report
{
    public sealed record Line(Diagnostic Diagnostic, bool Known);

    /// <summary>
    /// Marks each error the gate already knows. Per identity, the first occurrences up to the known count are known and
    /// the rest are new, so the new errors here are the ones <see cref="Gate.Decide"/> fails on. Warnings are never known.
    /// </summary>
    public static IReadOnlyList<Line> Classify(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string> known)
    {
        var remaining = known.GroupBy(i => i, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var lines = new List<Line>(diagnostics.Count);
        foreach (var d in diagnostics)
        {
            var isKnown = d.Severity == Severity.Error && remaining.TryGetValue(d.Identity, out var count) && count > 0;
            if (isKnown)
                remaining[d.Identity]--;
            lines.Add(new Line(d, isKnown));
        }

        return lines;
    }

    /// <summary>A GitHub Actions <c>::error</c> workflow command, which shows the error on the file in a pull request.</summary>
    /// <param name="file">The file's path relative to the workspace, with forward slashes.</param>
    public static string Annotation(Diagnostic d, string file) =>
        $"::error file={Property(file)},line={d.Line},title={Property(d.Code)}::{Data(d.Message)}";

    private static string Data(string s) =>
        s.Replace("%", "%25", StringComparison.Ordinal).Replace("\r", "%0D", StringComparison.Ordinal).Replace("\n", "%0A", StringComparison.Ordinal);

    private static string Property(string s) =>
        Data(s).Replace(":", "%3A", StringComparison.Ordinal).Replace(",", "%2C", StringComparison.Ordinal);
}
