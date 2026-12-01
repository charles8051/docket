using System.Text;

namespace Docket.Core;

/// <summary>
/// The ratchet. A baseline lists known errors by identity (<c>Code::Path::Subject</c>), one per line. A check fails on
/// an error that is not listed (see <see cref="Gate"/>). Identities carry no line numbers, so unrelated edits above an
/// error do not churn the file.
/// </summary>
public static class Baseline
{
    public sealed record Comparison(IReadOnlyList<string> Added, IReadOnlyList<string> Removed)
    {
        public bool Clean => Added.Count == 0 && Removed.Count == 0;
    }

    private const string Header =
        "# docket baseline: known errors, one identity per line (Code::Path::Subject).\n"
        + "# Regenerate with `docket baseline`. A check fails on an error that is not listed.\n";

    /// <summary>Identities from a baseline file. Blank lines and lines starting with <c>#</c> are ignored.</summary>
    public static IReadOnlyList<string> Parse(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();

    public static IReadOnlyList<string> Errors(DocGraph graph) =>
        graph.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Identity).Order(StringComparer.Ordinal).ToList();

    public static string Render(IEnumerable<string> identities) => Rewrite(null, identities);

    /// <summary>
    /// The baseline for <paramref name="identities"/>, keeping the comments in <paramref name="previous"/> that still
    /// mean something. A run of <c>#</c> lines directly above an entry explains that entry: it stays with the entry while
    /// the error remains, and goes with it when the error is fixed. Comments before the first entry and separated from it
    /// by a blank line describe the file, and stay at the top. Any other comment belonged to an entry that is gone.
    /// </summary>
    public static string Rewrite(string? previous, IEnumerable<string> identities)
    {
        var preamble = new List<string>();
        var notes = new Dictionary<string, Queue<List<string>>>(StringComparer.Ordinal);
        var pending = new List<string>();
        var seenEntry = false;
        foreach (var raw in (previous ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('#'))
            {
                if (!HeaderLines.Contains(line))
                    pending.Add(line);
            }
            else if (line.Length == 0)
            {
                if (!seenEntry)
                    preamble.AddRange(pending);
                pending = [];
            }
            else
            {
                seenEntry = true;
                if (!notes.TryGetValue(line, out var queue))
                    notes[line] = queue = new Queue<List<string>>();
                queue.Enqueue(pending);
                pending = [];
            }
        }

        var sb = new StringBuilder(Header);
        if (preamble.Count > 0)
            sb.Append(string.Concat(preamble.Select(l => l + "\n"))).Append('\n');
        foreach (var id in identities.Order(StringComparer.Ordinal))
        {
            if (notes.TryGetValue(id, out var queue) && queue.TryDequeue(out var note))
                sb.Append(string.Concat(note.Select(l => l + "\n")));
            sb.Append(id).Append('\n');
        }

        return sb.ToString();
    }

    private static readonly HashSet<string> HeaderLines = new(Header.Split('\n', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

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
