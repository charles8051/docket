using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Docket.Core;

/// <summary>
/// The citations someone still has to read against their decision, backed by the entries of the reviewed
/// file. It judges nothing: an entry covers a citation while the code window and decision text it hashed are unchanged.
/// Pure: the shell reads files, asks git and writes.
/// </summary>
public static partial class Worklist
{
    /// <summary>One citation of a live decision, with what a review of it would hash.</summary>
    public sealed record Site(Audit.Pair Pair, Reviews.Finding Finding)
    {
        public string Path => Pair.Citation.Path;

        public int Line => Pair.Citation.Line;

        public string Decision => Pair.Decision.Id;

        public string Target => $"{Path}:{Line}";
    }

    /// <summary>A citation to read. <paramref name="Previous"/> is the review its change expired, if any.</summary>
    public sealed record Listed(Site Site, Reviews.Entry? Previous)
    {
        public bool CodeChanged => Previous is not null && Previous.Finding.Code != Site.Finding.Code;

        public bool DecisionChanged => Previous is not null && Previous.Finding.DecisionHash != Site.Finding.DecisionHash;

        public string Why => Previous is null
            ? "new"
            : string.Join(", ", new[] { CodeChanged ? "code changed" : null, DecisionChanged ? "decision changed" : null }.OfType<string>());
    }

    /// <summary>A citation its entry still covers.</summary>
    public sealed record Judged(Site Site, Reviews.Entry Entry);

    /// <param name="Open">Citations no entry covers.</param>
    /// <param name="Known">Covered, recorded as <c>violates</c> or <c>unsure</c>.</param>
    /// <param name="Complying">Covered, recorded as <c>complies</c>.</param>
    /// <param name="Stale">Entries that cover no citation, including those an open citation shows as its history.</param>
    public sealed record Plan(
        IReadOnlyList<Listed> Open,
        IReadOnlyList<Judged> Known,
        IReadOnlyList<Judged> Complying,
        IReadOnlyList<Reviews.Entry> Stale);

    /// <summary>One site per citation and line of a live decision, ordered by decision so each is read once.</summary>
    public static IReadOnlyList<Site> Sites(DocGraph graph, Func<string, string> read)
    {
        var sources = new Dictionary<string, string[]>(StringComparer.Ordinal);
        return Audit.Pairs(graph, graph.Citations.Distinct(), read)
            .Select(p =>
            {
                var path = p.Citation.Path;
                if (!sources.TryGetValue(path, out var lines))
                    sources[path] = lines = Lines(read(path));
                var finding = new Reviews.Finding(path, p.Decision.Id,
                    Reviews.CodeHash(lines, p.Citation.Line, Audit.Before, Audit.After), Reviews.TextHash(p.DecisionText));
                return new Site(p, finding);
            })
            .OrderBy(s => s.Decision, StringComparer.Ordinal)
            .ThenBy(s => s.Path, StringComparer.Ordinal)
            .ThenBy(s => s.Line)
            .ToList();
    }

    /// <summary>
    /// Matches sites with entries as multisets, then gives each uncovered site the leftover entry of its
    /// file and decision that shares the most hashes with it.
    /// </summary>
    public static Plan Build(IReadOnlyList<Site> sites, IEnumerable<Reviews.Entry> entries)
    {
        var byKey = entries.GroupBy(e => e.Finding.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new Queue<Reviews.Entry>(g), StringComparer.Ordinal);
        var open = new List<Site>();
        var covered = new List<Judged>();
        foreach (var site in sites)
        {
            if (byKey.TryGetValue(site.Finding.Key, out var queue) && queue.TryDequeue(out var entry))
                covered.Add(new Judged(site, entry));
            else
                open.Add(site);
        }

        var stale = byKey.Values.SelectMany(q => q).ToList();
        var history = new Reviews.Entry?[open.Count];
        var used = new HashSet<int>();
        var candidates =
            from s in Enumerable.Range(0, open.Count)
            from e in Enumerable.Range(0, stale.Count)
            where Identity(stale[e].Finding) == Identity(open[s].Finding)
            let shared = (stale[e].Finding.Code == open[s].Finding.Code ? 1 : 0) + (stale[e].Finding.DecisionHash == open[s].Finding.DecisionHash ? 1 : 0)
            orderby shared descending, s, e
            select (s, e);
        foreach (var (s, e) in candidates)
        {
            if (history[s] is null && used.Add(e))
                history[s] = stale[e];
        }

        return new Plan(
            [.. open.Select((s, i) => new Listed(s, history[i]))],
            [.. covered.Where(j => j.Entry.Verdict != "complies")],
            [.. covered.Where(j => j.Entry.Verdict == "complies")],
            stale);
    }

    /// <summary>
    /// The sites <c>--review</c> names among <paramref name="selected"/>. <c>all</c> takes the open ones only, so it never
    /// overwrites a recorded violation, and only the first <paramref name="limit"/>, which are the ones a list shows. A target is <c>path:line</c>, with <c>@decision</c> to take one of several
    /// decisions cited on that line. <c>Missing</c> is the first target that names no site.
    /// </summary>
    public static (IReadOnlyList<Site> Targets, string? Missing) Targets(Plan plan, IReadOnlyList<Site> selected, IReadOnlyList<string> review, int limit = int.MaxValue)
    {
        var open = plan.Open.Select(o => o.Site).ToHashSet();
        var batch = selected.Where(open.Contains).Take(limit).ToHashSet();
        var targets = new HashSet<Site>();
        foreach (var target in review)
        {
            var named = selected.Where(s => target == "all" ? batch.Contains(s) : s.Target == target || $"{s.Target}@{s.Decision}" == target).ToList();
            if (named.Count == 0 && target != "all")
                return ([], target);
            targets.UnionWith(named);
        }

        return ([.. selected.Where(targets.Contains)], null);
    }

    /// <summary>
    /// The entries to add and remove to record <paramref name="verdict"/> for <paramref name="targets"/>. A target's
    /// earlier entry goes, and so does any stale entry of its file and decision that is not another site's history.
    /// </summary>
    public static (IReadOnlyList<Reviews.Entry> Add, IReadOnlyList<Reviews.Entry> Remove) Record(
        Plan plan, IReadOnlyList<Site> targets, string verdict, string rev, string by)
    {
        var chosen = targets.ToHashSet();
        var identities = targets.Select(t => Identity(t.Finding)).ToHashSet();
        // Entries are compared by reference: two equal lines are two reviews.
        var spoken = plan.Open.Where(o => !chosen.Contains(o.Site)).Select(o => o.Previous).OfType<Reviews.Entry>()
            .ToHashSet<Reviews.Entry>(ReferenceEqualityComparer.Instance);
        var remove = plan.Known.Concat(plan.Complying).Where(j => chosen.Contains(j.Site)).Select(j => j.Entry)
            .Concat(plan.Stale.Where(e => identities.Contains(Identity(e.Finding)) && !spoken.Contains(e)))
            .ToList();
        return ([.. targets.Select(t => new Reviews.Entry(t.Finding, by, verdict, rev))], remove);
    }

    /// <summary>
    /// The hunks of a <c>git diff -U0</c> that change lines <paramref name="from"/> to <paramref name="to"/> of the new
    /// file, which has <paramref name="total"/> lines. Empty when none does.
    /// </summary>
    public static string Hunks(string diff, int from, int to, int total)
    {
        var kept = new StringBuilder();
        var inside = false;
        foreach (var raw in diff.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var header = HunkHeader().Match(line);
            if (header.Success)
            {
                var start = int.Parse(header.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var count = header.Groups[2].Success ? int.Parse(header.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
                // A pure deletion sits after line `start`. After the window's last line it changes the window only at
                // the end of the file.
                inside = count == 0
                    ? start >= from - 1 && (start < to || to >= total)
                    : start <= to && start + count - 1 >= from;
                if (inside)
                    kept.Append(line).Append('\n');
            }
            else if (inside && line.Length > 0 && line[0] is '+' or '-' or '\\')
            {
                kept.Append(line).Append('\n');
            }
        }

        return kept.ToString().TrimEnd('\n');
    }

    /// <summary>What the reader is shown of one open citation.</summary>
    /// <param name="Target">What <c>--review</c> takes to record this citation.</param>
    /// <param name="Note">The previous entry's note.</param>
    /// <param name="Unreachable">The previous entry's commit is not in the repository.</param>
    /// <param name="Code">The whole window, when no diff of the code can be shown.</param>
    /// <param name="Section">The whole decision section, when no diff of it can be shown.</param>
    public sealed record Row(
        Listed Item,
        string Target,
        string? Note = null,
        bool Unreachable = false,
        string? DiffFrom = null,
        string? CodeDiff = null,
        string? DecisionDiff = null,
        string? Code = null,
        string? Section = null);

    /// <summary>A known citation and its entry's note.</summary>
    public sealed record KnownRow(Judged Judged, string? Note);

    /// <summary>The counts the summary reports. <paramref name="Shown"/> is how many of the listed citations got a row.</summary>
    public sealed record Counts(int Listed, int Shown, int Known, int Reviewed, int Stale);

    /// <param name="command">How to record a row, with <c>&lt;target&gt;</c> where the row's target goes.</param>
    public static string RenderText(string instructions, string command, IReadOnlyList<Row> rows, IReadOnlyList<KnownRow> known, Counts counts)
    {
        var sb = new StringBuilder(Normalize(instructions)).Append("\n\nrecord with: ").Append(command).Append('\n');
        string? decision = null;
        foreach (var row in rows)
        {
            var site = row.Item.Site;
            if (site.Decision != decision)
            {
                decision = site.Decision;
                sb.Append('\n').Append($"{decision} \"{site.Pair.Decision.Title}\"  {site.Pair.DocPath}  decision={site.Finding.DecisionHash}\n");
            }

            sb.Append($"  {Quote(row.Target)}  {row.Item.Why}\n");
            if (row.Item.Previous is { } previous)
            {
                sb.Append($"    previous: {Review(previous)}{(row.Unreachable ? " (rev is unreachable)" : "")}\n");
                Block(sb, "note", row.Note);
            }

            Block(sb, $"code diff since {Short(row.DiffFrom)}", row.CodeDiff);
            Block(sb, $"decision diff since {Short(row.DiffFrom)}", row.DecisionDiff);
            Block(sb, "code", row.Code);
            Block(sb, "decision", row.Section);
        }

        if (known.Count > 0)
        {
            sb.Append("\nknown (already judged)\n");
            foreach (var (judged, note) in known)
            {
                sb.Append($"  {judged.Site.Decision}  {judged.Site.Target}  {Review(judged.Entry)}\n");
                Block(sb, "note", note);
            }
        }

        sb.Append($"\nworklist: {counts.Listed} listed, {counts.Known} known, {counts.Reviewed} reviewed, {counts.Stale} stale\n");
        if (counts.Shown < counts.Listed)
            sb.Append($"showing {counts.Shown}; {counts.Listed - counts.Shown} more. Record these and run again, or narrow with --decision or a path, or pass --limit all\n");
        return sb.ToString();
    }

    /// <summary>JSON lines: the instructions, one per open citation, one per known one, then the counts.</summary>
    public static string RenderJson(string instructions, string command, IReadOnlyList<Row> rows, IReadOnlyList<KnownRow> known, Counts counts)
    {
        var lines = new List<string> { Line(new InstructionsLine(Normalize(instructions), command), DocketJson.Lines.InstructionsLine) };
        lines.AddRange(rows.Select(row => Line(
            new RowLine(
                row.Item.Site.Decision,
                row.Item.Site.Pair.DocPath,
                row.Item.Site.Finding.DecisionHash,
                row.Item.Site.Path,
                row.Item.Site.Line,
                row.Target,
                row.Item.Why,
                row.Item.Previous is { } p ? new PreviousLine(p.Verdict, row.Note, p.By, p.Rev, row.Unreachable) : null,
                row.CodeDiff is null && row.DecisionDiff is null ? null : row.DiffFrom,
                row.CodeDiff,
                row.DecisionDiff,
                row.Code,
                row.Section),
            DocketJson.Lines.RowLine)));
        lines.AddRange(known.Select(k => Line(
            new KnownLine(
                true,
                k.Judged.Site.Decision,
                k.Judged.Site.Path,
                k.Judged.Site.Line,
                k.Judged.Entry.Verdict,
                k.Note,
                k.Judged.Entry.By,
                k.Judged.Entry.Rev),
            DocketJson.Lines.KnownLine)));
        lines.Add(Line(new SummaryLine(counts), DocketJson.Lines.SummaryLine));
        return string.Concat(lines);
    }

    private static string Line<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) => JsonSerializer.Serialize(value, info) + "\n";

    // The shapes of the JSON lines. Property order is the order written.
    public sealed record InstructionsLine(string Instructions, string Review);

    public sealed record PreviousLine(string Verdict, string? Note, string By, string Rev, bool Unreachable);

    public sealed record RowLine(
        string Decision,
        string Doc,
        string DecisionHash,
        string Path,
        int Line,
        string Target,
        string Why,
        PreviousLine? Previous,
        string? DiffFrom,
        string? CodeDiff,
        string? DecisionDiff,
        string? Code,
        string? Section);

    public sealed record KnownLine(bool Known, string Decision, string Path, int Line, string Verdict, string? Note, string By, string Rev);

    public sealed record SummaryLine(Counts Summary);

    /// <summary><paramref name="value"/> as one shell argument, quoted only when it needs to be.</summary>
    public static string Quote(string value) => value.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'' or '$' or '&' or ';' or '(' or ')')
        ? $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'"
        : value;

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();

    private static string Review(Reviews.Entry e) => $"{e.Verdict} by {e.By} at {Short(e.Rev)}";

    private static string Short(string? rev) => rev is { Length: > 12 } && rev.All(char.IsAsciiHexDigit) ? rev[..12] : rev ?? "";

    private static void Block(StringBuilder sb, string label, string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        sb.Append($"    {label}:\n");
        foreach (var line in text.Split('\n'))
            sb.Append("      ").Append(line.TrimEnd('\r')).Append('\n');
    }

    private static (string Path, string Decision) Identity(Reviews.Finding f) => (f.Path, f.Decision);

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", RegexOptions.CultureInvariant)]
    private static partial Regex HunkHeader();
}
