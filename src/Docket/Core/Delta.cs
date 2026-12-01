using System.Text;

namespace Docket.Core;

/// <summary>
/// What one change did to the repository's reasoning: decisions added, superseded, removed or retitled, relations
/// changed, and the code in the change that cites a decision. Pure: two graphs and the changed source files in,
/// Markdown out. The shell decides which files changed.
/// </summary>
public static class Delta
{
    /// <summary>The first line of a non-empty report, so a workflow can find the comment it posted before.</summary>
    public const string Marker = "<!-- docket:delta -->";

    /// <param name="Superseded">Decisions live at the base and superseded now, each with the code that still cites it.</param>
    /// <param name="Removed">Decisions at the base that are gone.</param>
    /// <param name="Retitled">Decisions whose heading text changed, as (before, after).</param>
    /// <param name="Relations">Docs whose relations changed: the doc now (or at the base, if it is gone), and each edge added or removed.</param>
    /// <param name="Cited">Citations in the changed files, explained.</param>
    public sealed record Report(
        IReadOnlyList<DecisionNode> Added,
        IReadOnlyList<(DecisionNode Decision, IReadOnlyList<Citation> StillCitedBy)> Superseded,
        IReadOnlyList<DecisionNode> Removed,
        IReadOnlyList<(DecisionNode Before, DecisionNode After)> Retitled,
        IReadOnlyList<(DocNode Doc, IReadOnlyList<Edge> AddedEdges, IReadOnlyList<Edge> RemovedEdges)> Relations,
        IReadOnlyList<Why.Explanation> Cited
    )
    {
        public bool IsEmpty =>
            Added.Count == 0 && Superseded.Count == 0 && Removed.Count == 0 && Retitled.Count == 0 && Relations.Count == 0 && Cited.Count == 0;
    }

    /// <summary>
    /// The cited source files in a change: new since the base, or with text that differs from it. CRLF is folded to LF
    /// before comparing, as git stores text, so a CRLF checkout does not put every file in the change.
    /// </summary>
    /// <param name="files">The files now.</param>
    /// <param name="baseFiles">The files at the base.</param>
    /// <param name="cited">Whether a file is read for citations.</param>
    public static IReadOnlySet<string> ChangedSources(
        IEnumerable<string> files,
        IEnumerable<string> baseFiles,
        Func<string, bool> cited,
        Func<string, string> readNow,
        Func<string, string> readBase
    )
    {
        var atBase = baseFiles.ToHashSet(StringComparer.Ordinal);
        return files
            .Where(cited)
            .Where(f => !atBase.Contains(f) || Lf(readBase(f)) != Lf(readNow(f)))
            .ToHashSet(StringComparer.Ordinal);

        static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <param name="changedSources">Source files whose text differs from the base, or that are new.</param>
    public static Report Compute(DocGraph before, DocGraph after, IReadOnlySet<string> changedSources)
    {
        var beforeDecisions = Unique(before.Decisions, d => d.Id);
        var afterDecisions = Unique(after.Decisions, d => d.Id);

        var added = after.Decisions.Where(d => !beforeDecisions.ContainsKey(d.Id)).ToList();
        var removed = before.Decisions.Where(d => !afterDecisions.ContainsKey(d.Id)).ToList();
        var superseded = after
            .Decisions.Where(d => d.SupersededBy is not null && beforeDecisions.TryGetValue(d.Id, out var was) && was.SupersededBy is null)
            .Select(d => (d, (IReadOnlyList<Citation>)after.Citations.Where(c => c.Target == d.Id).ToList()))
            .ToList();
        var retitled = after
            .Decisions.Where(d => beforeDecisions.TryGetValue(d.Id, out var was) && Permanence.Normalize(was.Title) != Permanence.Normalize(d.Title))
            .Select(d => (beforeDecisions[d.Id], d))
            .ToList();

        var relations = new List<(DocNode, IReadOnlyList<Edge>, IReadOnlyList<Edge>)>();
        var beforeEdges = RelationEdges(before);
        var afterEdges = RelationEdges(after);
        var afterDocs = Unique(after.Docs, d => d.Id);
        var beforeDocs = Unique(before.Docs, d => d.Id);
        foreach (var docId in beforeEdges.Keys.Union(afterEdges.Keys).Order(StringComparer.Ordinal))
        {
            var was = beforeEdges.GetValueOrDefault(docId) ?? [];
            var now = afterEdges.GetValueOrDefault(docId) ?? [];
            var gained = now.Except(was).ToList();
            var lost = was.Except(now).ToList();
            if (gained.Count == 0 && lost.Count == 0)
                continue;
            var doc = afterDocs.GetValueOrDefault(docId) ?? beforeDocs[docId];
            relations.Add((doc, gained, lost));
        }

        var cited = Why.Explain(after, after.Citations.Where(c => changedSources.Contains(c.Path)));
        return new Report(added, superseded, removed, retitled, relations, cited);
    }

    /// <summary>
    /// The report as Markdown for a pull-request comment, or an empty string when nothing changed. Paths are code spans,
    /// not links: a comment does not resolve repository-relative links.
    /// </summary>
    public static string Render(Report report, string baseLabel)
    {
        if (report.IsEmpty)
            return "";

        var sb = new StringBuilder();
        sb.Append(Marker).Append('\n');
        sb.Append("## Decision changes\n\n");
        sb.Append("Compared with ").Append(Code(baseLabel)).Append(".\n");

        Section(sb, "Added", report.Added, d => $"{Code(d.Id)} {Title(d)}");
        Section(
            sb,
            "Superseded",
            report.Superseded,
            s =>
            {
                var line = $"{Code(s.Decision.Id)} {Title(s.Decision)}, by {Code(s.Decision.SupersededBy!)}";
                return s.StillCitedBy.Count == 0
                    ? line
                    : line + "\n" + string.Join("\n", s.StillCitedBy.Select(c => $"  - still cited at {Code($"{c.Path}:{c.Line}")}"));
            }
        );
        Section(sb, "Removed", report.Removed, d => $"{Code(d.Id)} {Title(d)}");
        Section(sb, "Retitled", report.Retitled, r => $"{Code(r.After.Id)} {Quote(r.Before.Title)} is now {Quote(r.After.Title)}");
        Section(
            sb,
            "Relations",
            report.Relations,
            r =>
            {
                var changes = r.AddedEdges.Select(e => $"adds {Name(e)} {Code(e.To)}").Concat(r.RemovedEdges.Select(e => $"drops {Name(e)} {Code(e.To)}"));
                return $"{Code(r.Doc.Path)} {string.Join(", ", changes)}";
            }
        );

        var current = report.Cited.Where(e => e.Decision?.SupersededBy is null).ToList();
        var stale = report.Cited.Where(e => e.Decision?.SupersededBy is not null).ToList();
        Section(sb, "Code in this change that cites a superseded decision", stale, e => $"{At(e)} cites {Code(e.Citation.Target)} {Title(e.Decision!)}, {Now(e)}");
        Section(sb, "Code in this change that cites a decision", current, e => $"{At(e)} cites {Code(e.Citation.Target)} {Target(e)}");
        return sb.ToString();
    }

    private static void Section<T>(StringBuilder sb, string heading, IReadOnlyList<T> items, Func<T, string> line)
    {
        if (items.Count == 0)
            return;
        sb.Append("\n### ").Append(heading).Append("\n\n");
        foreach (var item in items)
            sb.Append("- ").Append(line(item)).Append('\n');
    }

    private static string At(Why.Explanation e) => Code($"{e.Citation.Path}:{e.Citation.Line}");

    private static string Target(Why.Explanation e) =>
        e.Decision is { } d ? Title(d)
        : e.Doc is { } doc ? $"({Code(doc.Path)})"
        : "";

    /// <summary>Where a superseded citation should point now, following the chain as <see cref="Why"/> does.</summary>
    private static string Now(Why.Explanation e)
    {
        var last = e.Successors.Count > 0 ? e.Successors[^1] : e.Decision!;
        return last.SupersededBy switch
        {
            null => $"now {Code(last.Id)}",
            var next when next == e.Decision!.Id || e.Successors.Any(s => s.Id == next) => $"whose chain loops back to {Code(next)}",
            var next when e.Dangling => $"whose chain ends at {Code(next)}, which names nothing",
            var next => $"now {Code(next)}",
        };
    }

    private static string Name(Edge e) => e.Kind["relation:".Length..];

    private static string Title(DecisionNode d) => d.Title.Length == 0 ? "" : Quote(d.Title);

    private static string Quote(string text) => text.Length == 0 ? "(untitled)" : $"\"{Escape(text)}\"";

    /// <summary>A code span that holds any text: the fence is one backtick longer than the longest run inside.</summary>
    private static string Code(string text)
    {
        var longest = 0;
        var run = 0;
        foreach (var ch in text)
        {
            run = ch == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var fence = new string('`', longest + 1);
        var pad = longest > 0 ? " " : "";
        return $"{fence}{pad}{text}{pad}{fence}";
    }

    /// <summary>A title is heading text, which may hold Markdown. Escape what would change how the list item renders.</summary>
    private static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '|' or '#' or '~' or '&')
                sb.Append('\\');
            sb.Append(ch);
        }

        return sb.ToString();
    }

    private static Dictionary<string, List<Edge>> RelationEdges(DocGraph graph) =>
        graph
            .Edges.Where(e => e.Kind.StartsWith("relation:", StringComparison.Ordinal))
            .GroupBy(e => e.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Distinct().ToList(), StringComparer.Ordinal);

    // Ids are unique in a built graph; the first wins should that ever stop holding, rather than throwing.
    private static Dictionary<string, T> Unique<T>(IEnumerable<T> items, Func<T, string> key)
    {
        var map = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var item in items)
            map.TryAdd(key(item), item);
        return map;
    }
}
