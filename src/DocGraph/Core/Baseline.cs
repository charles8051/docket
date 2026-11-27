namespace DocGraph.Core;

/// <summary>
/// The ratchet. A baseline lists known errors by identity (<c>Code::Path::Subject</c>), one per line. A check against
/// it fails on an error that is not listed, and equally on a listed error that is gone, so the list only shrinks and
/// always stays true. Identities carry no line numbers, so unrelated edits above an error do not churn the file.
/// </summary>
public static class Baseline
{
    public sealed record Comparison(IReadOnlyList<string> Added, IReadOnlyList<string> Removed)
    {
        public bool Clean => Added.Count == 0 && Removed.Count == 0;
    }

    private const string Header =
        "# docgraph baseline: known errors, one identity per line (Code::Path::Subject).\n"
        + "# Regenerate with `docgraph baseline`. A check fails when an error is added, or fixed but still listed.\n";

    /// <summary>Identities from a baseline file. Blank lines and lines starting with <c>#</c> are ignored.</summary>
    public static IReadOnlyList<string> Parse(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();

    public static IReadOnlyList<string> Errors(DocGraph graph) =>
        graph.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Identity).Order(StringComparer.Ordinal).ToList();

    public static string Render(IEnumerable<string> identities) =>
        Header + string.Concat(identities.Order(StringComparer.Ordinal).Select(i => i + "\n"));

    /// <summary>Multiset comparison, so one error becoming two is a change rather than a match.</summary>
    public static Comparison Compare(IEnumerable<string> found, IEnumerable<string> expected)
    {
        var foundList = found.ToList();
        var expectedList = expected.ToList();
        return new Comparison(Difference(foundList, expectedList), Difference(expectedList, foundList));
    }

    private static List<string> Difference(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var remaining = right.GroupBy(id => id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var extra = new List<string>();
        foreach (var id in left.Order(StringComparer.Ordinal))
        {
            if (remaining.TryGetValue(id, out var count) && count > 0)
                remaining[id] = count - 1;
            else
                extra.Add(id);
        }

        return extra;
    }
}
