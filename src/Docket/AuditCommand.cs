using Docket.Core;

namespace Docket;

/// <summary>
/// Shell for <c>docket audit</c>. Reads the reviewed file, lists what <see cref="Worklist"/> leaves open with the diffs
/// git gives, or records verdicts.
/// </summary>
internal static class AuditCommand
{
    public sealed record Settings(
        string Repo,
        bool NamedRepo,
        string? Since,
        bool Narrowed,
        bool AsJson,
        string? ReviewedFile,
        string? ReviewedName,
        IReadOnlyList<string> Review,
        string Verdict,
        string? Note,
        string By,
        bool Prune,
        IReadOnlyList<string> Decisions,
        int Limit);

    /// <summary>How many listed citations a run shows without <c>--limit</c>: few enough for an agent to read whole.</summary>
    public const int DefaultLimit = 50;

    /// <summary>
    /// The citations to audit: all of them, those in the named files, and with <paramref name="since"/> those whose
    /// source file or decision doc changed. Null after printing why, when a path is bad.
    /// </summary>
    public static IReadOnlyList<Citation>? Select(
        DocGraph graph,
        IReadOnlyList<string> files,
        Func<string, string> read,
        IReadOnlyList<string> baseFiles,
        Func<string, string> readBase,
        CheckOptions options,
        string repo,
        string? since,
        IReadOnlyList<string> paths,
        bool ignoresCase)
    {
        var selected = graph.Citations.AsEnumerable();
        if (paths.Count > 0)
        {
            var wanted = paths.Select(p => Path.GetRelativePath(repo, Path.GetFullPath(p)).Replace(Path.DirectorySeparatorChar, '/').TrimEnd('/')).ToList();
            var selection = Why.Select(wanted, files, ignoresCase);
            if (selection.Outside is not null || selection.Empty.Count > 0)
            {
                Console.Error.WriteLine("docket audit: a path is outside the repository or names no source file");
                return null;
            }

            var chosen = selection.Sources.ToHashSet(StringComparer.Ordinal);
            selected = selected.Where(c => chosen.Contains(c.Path));
        }

        if (since is not null)
        {
            // A pair is touched when its source file changed or the doc holding its decision changed.
            bool Wanted(string f) => options.IsCited(f) || DocketRun.IsMarkdown(f);
            var now = files.Where(Wanted).ToDictionary(f => f, read, StringComparer.Ordinal);
            var atBase = baseFiles.Where(Wanted).ToDictionary(f => f, readBase, StringComparer.Ordinal);
            var changed = Delta.ChangedSources(now, atBase);
            var docPaths = graph.Docs.ToDictionary(d => d.Id, d => d.Path, StringComparer.Ordinal);
            var docOf = graph.Decisions.ToDictionary(d => d.Id, d => docPaths.GetValueOrDefault(d.DocId), StringComparer.Ordinal);
            selected = selected.Where(c => changed.Contains(c.Path) || (docOf.GetValueOrDefault(c.Target) is { } docPath && changed.Contains(docPath)));
        }

        return selected.ToList();
    }

    public static int Run(Settings s, DocGraph graph, IReadOnlyList<Citation> selected, CheckOptions options, Func<string, string> read)
    {
        if (options.Citations is not { Count: > 0 })
            return Fail("no code is read for citations; set `citations` in .docket.json");
        if (s.ReviewedFile is null && (s.Review.Count > 0 || s.Prune))
            return Fail("--review and --prune need a reviewed file; set `reviewed` in .docket.json");

        string? previous = null;
        var retired = 0;
        IReadOnlyList<Reviews.Entry> entries = [];
        if (s.ReviewedFile is not null && File.Exists(s.ReviewedFile))
        {
            previous = File.ReadAllText(s.ReviewedFile);
            var (parsed, malformed, old) = Reviews.Parse(previous);
            if (malformed.Count > 0)
                return Fail($"{s.ReviewedName}: line {string.Join(", ", malformed)} is not a reviewed finding");
            entries = parsed;
            retired = old;
        }

        if (retired > 0)
            Console.Error.WriteLine($"docket audit: {s.ReviewedName} holds {retired} line(s) from the removed cite and drift checks; --review or --prune drops them");

        // Every site is matched, whatever the run is narrowed to, so an entry is never stale for being out of view.
        var unknown = s.Decisions.Where(d => graph.Decisions.All(x => x.Id != d)).ToList();
        if (unknown.Count > 0)
            return Fail($"--decision {string.Join(", ", unknown)}: no such decision");

        var sites = Worklist.Sites(graph, read);
        var plan = Worklist.Build(sites, entries);
        bool Chosen(string decision) => s.Decisions.Count == 0 || s.Decisions.Contains(decision);
        var wanted = selected.Where(c => Chosen(c.Target)).ToHashSet();
        var inView = sites.Where(x => wanted.Contains(x.Pair.Citation)).ToList();
        var paths = selected.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        var stale = plan.Stale.Where(e => (!s.Narrowed || paths.Contains(e.Finding.Path)) && Chosen(e.Finding.Decision)).ToList();
        IReadOnlyList<Reviews.Entry> pruned = s.Prune ? stale : [];

        if (s.Review.Count > 0)
            return RecordReviews(s, plan, inView, entries, previous, pruned);

        var notes = Reviews.Notes(previous);
        var visible = inView.ToHashSet();
        var git = new History(s.Repo);
        var open = plan.Open.Where(o => visible.Contains(o.Site)).ToList();
        var rows = open.Take(s.Limit).Select(o => RowFor(s, o, sites, notes, git, read)).ToList();
        var known = plan.Known.Where(k => visible.Contains(k.Site)).Select(k => new Worklist.KnownRow(k, notes.GetValueOrDefault(k.Entry.Line))).ToList();
        var counts = new Worklist.Counts(open.Count, rows.Count, known.Count, plan.Complying.Count(c => visible.Contains(c.Site)), stale.Count);
        var repo = s.NamedRepo ? $" --repo {Quote(s.Repo)}" : "";
        var command = $"docket audit{repo} --review <target> --verdict complies|violates|unsure --by <name> --note \"<why>\"";
        Console.Write(s.AsJson
            ? Worklist.RenderJson(Instructions(), command, rows, known, counts)
            : Worklist.RenderText(Instructions(), command, rows, known, counts));

        if (pruned.Count > 0 || (s.Prune && retired > 0))
        {
            Write(s, entries, previous, [], pruned);
            Console.Error.WriteLine($"docket audit: {s.ReviewedName}: {pruned.Count} stale entr{(pruned.Count == 1 ? "y" : "ies")} removed");
        }

        return 0;
    }

    private static int RecordReviews(
        Settings s,
        Worklist.Plan plan,
        IReadOnlyList<Worklist.Site> inView,
        IReadOnlyList<Reviews.Entry> entries,
        string? previous,
        IReadOnlyList<Reviews.Entry> pruned)
    {
        var (targets, missing) = Worklist.Targets(plan, inView, s.Review, s.Limit);
        if (missing is not null)
            return Fail($"--review {missing}: no citation of a live decision there");

        // The entry names the commit that was read, so nothing but the reviewed file may differ from it.
        string rev;
        try
        {
            var changes = RepoFiles.Run(s.Repo, ["status", "--porcelain", "--untracked-files=all", "--", ":/", $":(exclude,literal){s.ReviewedName}"]);
            if (changes.Length > 0)
                return Fail("--review: the tree has uncommitted changes; commit them first, so the entry names what was read");
            rev = RepoFiles.Run(s.Repo, ["rev-parse", "--verify", "HEAD^{commit}"]).Trim();
        }
        catch (InvalidOperationException ex)
        {
            return Fail($"--review: {ex.Message}");
        }

        var (add, remove) = Worklist.Record(plan, targets, s.Verdict, rev, s.By);
        if (add.Count > 0 || remove.Count > 0 || pruned.Count > 0)
            Write(s, entries, previous, add, [.. remove, .. pruned]);
        var recorded = targets.ToHashSet();
        var left = plan.Open.Count(o => inView.Contains(o.Site) && !recorded.Contains(o.Site));
        Console.Error.WriteLine($"docket audit: {s.ReviewedName}: {add.Count} review(s) recorded as {s.Verdict}; {left} still listed");
        return 0;
    }

    private static void Write(
        Settings s,
        IReadOnlyList<Reviews.Entry> entries,
        string? previous,
        IReadOnlyList<Reviews.Entry> add,
        IReadOnlyList<Reviews.Entry> remove)
    {
        var gone = remove.ToHashSet<Reviews.Entry>(ReferenceEqualityComparer.Instance);
        var kept = entries.Where(e => !gone.Contains(e)).Concat(add).ToList();
        var notes = s.Note is null ? null : add.Select(e => e.Line).Distinct().ToDictionary(l => l, _ => s.Note, StringComparer.Ordinal);
        // A replaced entry's note goes with it, even when the new line is the same.
        var comments = notes is null ? previous : Reviews.WithoutNotes(previous, notes.Keys);
        File.WriteAllText(s.ReviewedFile!, Reviews.Render(comments, kept, notes));
    }

    private static Worklist.Row RowFor(
        Settings s,
        Worklist.Listed item,
        IReadOnlyList<Worklist.Site> sites,
        IReadOnlyDictionary<string, string> notes,
        History git,
        Func<string, string> read)
    {
        var site = item.Site;
        var shared = sites.Count(x => x.Path == site.Path && x.Line == site.Line) > 1;
        var target = shared ? $"{site.Target}@{site.Decision}" : site.Target;
        var row = new Worklist.Row(item, Quote(target));
        if (item.Previous is { } previous)
            row = row with { Note = notes.GetValueOrDefault(previous.Line) };

        // The entry's commit says what moved since it was read; --since covers a citation nobody has read.
        var from = item.Previous?.Rev ?? s.Since;
        if (from is null)
            return row;
        var section = site.Pair.DecisionText;
        if (item.Previous is not null && !git.Has(from))
            return row with { Unreachable = true, Code = site.Pair.Code, Section = section };

        var code = read(site.Path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');
        var total = code.Length - (code[^1].Length == 0 ? 1 : 0);
        var codeDiff = item.Previous is null || item.CodeChanged
            ? git.Diff(from, site.Path, Math.Max(1, site.Line - Audit.Before), Math.Min(total, site.Line + Audit.After), total)
            : null;
        var heading = site.Pair.HeadingLine;
        var decisionDiff = item.Previous is null || item.DecisionChanged
            ? git.Diff(from, site.Pair.DocPath, heading, heading + section.Split('\n').Length - 1, int.MaxValue)
            : null;
        return row with
        {
            DiffFrom = from,
            CodeDiff = codeDiff,
            DecisionDiff = decisionDiff,
            // Something changed that git cannot show against that commit: show it whole.
            Code = item.CodeChanged && codeDiff is null ? site.Pair.Code : null,
            Section = item.DecisionChanged && decisionDiff is null ? section : null,
        };
    }

    /// <summary>Git, asked once per commit and file.</summary>
    private sealed class History(string repo)
    {
        private readonly Dictionary<string, bool> _commits = new(StringComparer.Ordinal);
        private readonly Dictionary<(string, string), string?> _diffs = [];

        public bool Has(string rev)
        {
            if (!_commits.TryGetValue(rev, out var has))
                _commits[rev] = has = Try(["cat-file", "-e", $"{rev}^{{commit}}"]) is not null;
            return has;
        }

        /// <summary>The hunks since <paramref name="rev"/> within the lines given, or null when there are none to show:
        /// nothing changed there, or the file was not at that path then.</summary>
        public string? Diff(string rev, string path, int from, int to, int total)
        {
            if (!_diffs.TryGetValue((rev, path), out var diff))
            {
                _diffs[(rev, path)] = diff = Try(["cat-file", "-e", $"{rev}:./{path}"]) is null
                    ? null
                    : Try(["diff", "--no-color", "--no-ext-diff", "--no-textconv", "-U0", rev, "--", $":(literal){path}"]);
            }

            var hunks = diff is null ? "" : Worklist.Hunks(diff, from, to, total);
            return hunks.Length == 0 ? null : hunks;
        }

        private string? Try(string[] args)
        {
            try
            {
                return RepoFiles.Run(repo, args);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    private static string Quote(string value) => value.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'' or '$' or '&' or ';' or '(' or ')')
        ? $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'"
        : value;

    private static string Instructions()
    {
        using var stream = typeof(AuditCommand).Assembly.GetManifestResourceStream("WorklistInstructions.txt")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"docket audit: {message}");
        return 2;
    }
}
