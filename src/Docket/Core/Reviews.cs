using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Docket.Core;

/// <summary>
/// Audit findings someone has read and decided to keep. An entry names a finding without a line number and records
/// hashes of the code and decision text the reviewer read, so a review holds while those stay the same and expires
/// when either changes. Pure: the shell reads and writes the file.
/// </summary>
public static partial class Reviews
{
    /// <summary>What a reader may record about one citation's site.</summary>
    public static readonly IReadOnlyList<string> Verdicts = ["complies", "violates", "unsure"];

    /// <summary>One thing that was read: a <c>cite</c> flag, a <c>drift</c> pair or a <c>site</c> from the worklist, with
    /// what it was judged on.</summary>
    /// <param name="Sibling">For <c>cite</c>, the decision the citation lost to; otherwise null.</param>
    /// <param name="Code">Hash of the code window the check reads.</param>
    /// <param name="DecisionHash">Hash of the cited decision's text.</param>
    /// <param name="SiblingHash">Hash of the sibling's text; null unless <c>cite</c>.</param>
    public sealed record Finding(
        string Check,
        string Path,
        string Decision,
        string? Sibling,
        string Code,
        string DecisionHash,
        string? SiblingHash)
    {
        /// <summary>The finding's line in the file, without who reviewed it. Two findings match when their keys are equal.</summary>
        public string Key
        {
            get
            {
                var identity = Sibling is null ? $"{Check}::{Escape(Path)}::{Decision}" : $"{Check}::{Escape(Path)}::{Decision}::{Sibling}";
                var fields = $"code={Code} decision={DecisionHash}";
                return SiblingHash is null ? $"{identity} {fields}" : $"{identity} {fields} other={SiblingHash}";
            }
        }
    }

    /// <summary>A recorded review: the finding and who read it.</summary>
    /// <param name="Verdict">For <c>site</c>, one of <see cref="Verdicts"/>; otherwise null.</param>
    /// <param name="Rev">For <c>site</c>, the commit the reviewer read; otherwise null. It does not affect matching.</param>
    public sealed record Entry(Finding Finding, string By, string? Verdict = null, string? Rev = null)
    {
        public string Line => Verdict is null
            ? $"{Finding.Key} by={Escape(By)}"
            : $"{Finding.Key} verdict={Verdict} rev={Rev} by={Escape(By)}";
    }

    /// <summary>What matching found.</summary>
    /// <param name="Open">Items no entry covers. Report these.</param>
    /// <param name="Reviewed">Items an entry covers. Count, do not report.</param>
    /// <param name="Stale">Entries in scope that no item matches: the citation was fixed or moved, or the code or a
    /// decision changed since the review.</param>
    public sealed record Outcome<T>(IReadOnlyList<T> Open, IReadOnlyList<T> Reviewed, IReadOnlyList<Entry> Stale);

    public const string Header =
        "# docket reviewed audit findings: one per line. An entry stops matching when the code or a decision it hashes changes.\n"
        + "# Add entries with `docket audit --review <path:line> --note <why>`; remove stale ones with `--prune`.\n";

    private static readonly HashSet<string> HeaderLines = new(Header.Split('\n', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    /// <summary>Hex digits kept from each SHA-256. Twelve make an accidental match within one identity negligible.</summary>
    public const int HashLength = 12;

    public static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..HashLength];

    /// <summary>
    /// Hash of the lines <paramref name="before"/> above to <paramref name="after"/> below <paramref name="line"/>
    /// (1-based). Citations are removed as the citation scanner finds them, each line is trimmed and blank lines are
    /// dropped, so reindenting, adding blank lines or citing another decision does not change it. Other <c>[[...]]</c>
    /// text is code and is hashed.
    /// </summary>
    public static string CodeHash(IReadOnlyList<string> lines, int line, int before, int after)
    {
        var from = Math.Max(1, line - before);
        var to = Math.Min(lines.Count, line + after);
        var kept = Enumerable.Range(from, Math.Max(0, to - from + 1))
            .Select(n => Citations.WithoutCitations(lines[n - 1]).Trim())
            .Where(l => l.Length > 0);
        return Hash(string.Join('\n', kept));
    }

    /// <summary>Hash of a decision's text with every run of whitespace collapsed to one space.</summary>
    public static string TextHash(string text) => Hash(Whitespace().Replace(text, " ").Trim());

    /// <summary>
    /// Pairs items with entries as multisets: an entry covers one item whose finding has an equal key. An entry left
    /// over is stale only when <paramref name="inScope"/> says this run could have produced its finding; entries for
    /// checks or files the run did not look at are neither matched nor stale.
    /// </summary>
    public static Outcome<T> Match<T>(IEnumerable<T> items, Func<T, Finding> finding, IEnumerable<Entry> entries, Func<Entry, bool> inScope)
    {
        var remaining = new Dictionary<string, Queue<Entry>>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            if (!remaining.TryGetValue(e.Finding.Key, out var queue))
                remaining[e.Finding.Key] = queue = new Queue<Entry>();
            queue.Enqueue(e);
        }

        var open = new List<T>();
        var reviewed = new List<T>();
        foreach (var item in items)
        {
            if (remaining.TryGetValue(finding(item).Key, out var queue) && queue.TryDequeue(out _))
                reviewed.Add(item);
            else
                open.Add(item);
        }

        var stale = remaining.Values.SelectMany(q => q).Where(inScope).ToList();
        return new Outcome<T>(open, reviewed, stale);
    }

    /// <summary>
    /// The findings <c>--review</c> records. <c>all</c> takes every reported finding; otherwise each finding reported at
    /// a listed <c>path:line</c> site, once however often the site is listed. Equal findings at different sites each
    /// count, so each gets its own entry, as matching needs. <paramref name="Missing"/> is the first listed site where
    /// nothing was reported; the run records nothing then.
    /// </summary>
    public static (IReadOnlyList<Finding> Targets, string? Missing) Targets(IReadOnlyList<(string Site, Finding Finding)> reported, IReadOnlyList<string> review)
    {
        if (review.Contains("all"))
            return ([.. reported.Select(r => r.Finding)], null);

        var sites = new HashSet<string>(StringComparer.Ordinal);
        foreach (var site in review)
        {
            if (!reported.Any(r => r.Site == site))
                return ([], site);
            sites.Add(site);
        }

        return ([.. reported.Where(r => sites.Contains(r.Site)).Select(r => r.Finding)], null);
    }

    /// <summary>The entries from a reviewed file, and the 1-based numbers of lines that are not entries.</summary>
    public static (IReadOnlyList<Entry> Entries, IReadOnlyList<int> Malformed) Parse(string text)
    {
        var entries = new List<Entry>();
        var malformed = new List<int>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (ParseLine(line) is { } entry)
                entries.Add(entry);
            else
                malformed.Add(i + 1);
        }

        return (entries, malformed);
    }

    public static Entry? ParseLine(string line)
    {
        var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
            return null;
        var parts = tokens[0].Split("::");
        if (parts.Length is not (3 or 4) || parts[0] is not ("cite" or "drift" or "site") || (parts[0] == "cite") != (parts.Length == 4))
            return null;

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in tokens.Skip(1))
        {
            var eq = token.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0 || !fields.TryAdd(token[..eq], token[(eq + 1)..]))
                return null;
        }

        var cite = parts[0] == "cite";
        var site = parts[0] == "site";
        string[] expected = cite ? ["code", "decision", "other", "by"] : site ? ["code", "decision", "verdict", "rev", "by"] : ["code", "decision", "by"];
        if (fields.Count != expected.Length || expected.Any(k => !fields.ContainsKey(k)))
            return null;
        if (!IsHash(fields["code"]) || !IsHash(fields["decision"]) || (cite && !IsHash(fields["other"])))
            return null;
        // The rev is passed to git, so only a commit id is accepted.
        if (site && (!Verdicts.Contains(fields["verdict"]) || !IsCommit(fields["rev"])))
            return null;
        if (Unescape(parts[1]) is not { Length: > 0 } path || Unescape(fields["by"]) is not { Length: > 0 } by)
            return null;

        var finding = new Finding(parts[0], path, parts[2], cite ? parts[3] : null, fields["code"], fields["decision"], cite ? fields["other"] : null);
        return new Entry(finding, by, site ? fields["verdict"] : null, site ? fields["rev"] : null);
    }

    /// <summary>
    /// The reviewed file for <paramref name="entries"/>, keeping the notes in <paramref name="previous"/>. A run of
    /// <c>#</c> lines directly above an entry is that entry's note and moves with it; it goes when the entry goes.
    /// Comments before the first entry, set off by a blank line, stay at the top. <paramref name="notes"/> gives new
    /// entries their notes, keyed by <see cref="Entry.Line"/>. Entries are written by check, path, then decision, so
    /// reviews of different sites change different lines.
    /// </summary>
    public static string Render(string? previous, IEnumerable<Entry> entries, IReadOnlyDictionary<string, string>? notes = null)
    {
        var (preamble, kept) = ReadComments(previous);

        var sb = new StringBuilder(Header);
        if (preamble.Count > 0)
            sb.Append(string.Concat(preamble.Select(l => l + "\n"))).Append('\n');
        var ordered = entries
            .OrderBy(e => e.Finding.Check, StringComparer.Ordinal)
            .ThenBy(e => e.Finding.Path, StringComparer.Ordinal)
            .ThenBy(e => e.Finding.Decision, StringComparer.Ordinal)
            .ThenBy(e => e.Line, StringComparer.Ordinal);
        foreach (var line in ordered.Select(e => e.Line))
        {
            if (kept.TryGetValue(line, out var queue) && queue.TryDequeue(out var note))
                sb.Append(string.Concat(note.Select(l => l + "\n")));
            else if (notes is not null && notes.TryGetValue(line, out var fresh) && fresh.Trim().Length > 0)
                sb.Append(string.Concat(fresh.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => $"# {l.Trim()}".TrimEnd() + "\n")));
            sb.Append(line).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>The note above each entry that has one, keyed by the entry's line, without the <c>#</c>.</summary>
    public static IReadOnlyDictionary<string, string> Notes(string? text) =>
        ReadComments(text).Kept
            .Select(e => (e.Key, Note: string.Join('\n', e.Value.SelectMany(n => n).Select(l => l.TrimStart('#').Trim()).Distinct()).Trim()))
            .Where(e => e.Note.Length > 0)
            .ToDictionary(e => e.Key, e => e.Note, StringComparer.Ordinal);

    /// <summary><paramref name="text"/> without the comment lines above any of <paramref name="lines"/>.</summary>
    public static string? WithoutNotes(string? text, IEnumerable<string> lines)
    {
        if (text is null)
            return null;
        var drop = lines.ToHashSet(StringComparer.Ordinal);
        var kept = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (drop.Contains(line.Trim()))
            {
                while (kept.Count > 0 && kept[^1].TrimStart().StartsWith('#') && !HeaderLines.Contains(kept[^1].Trim()))
                    kept.RemoveAt(kept.Count - 1);
            }

            kept.Add(line);
        }

        return string.Join('\n', kept);
    }

    /// <summary>The comments of a reviewed file: those above the first blank line, and each entry line's own.</summary>
    private static (List<string> Preamble, Dictionary<string, Queue<List<string>>> Kept) ReadComments(string? text)
    {
        var preamble = new List<string>();
        var kept = new Dictionary<string, Queue<List<string>>>(StringComparer.Ordinal);
        var pending = new List<string>();
        var seenEntry = false;
        foreach (var raw in (text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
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
                if (!kept.TryGetValue(line, out var queue))
                    kept[line] = queue = new Queue<List<string>>();
                queue.Enqueue(pending);
                pending = [];
            }
        }

        return (preamble, kept);
    }

    private static bool IsCommit(string value) =>
        value.Length is >= 7 and <= 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>Spaces, backslashes, colons and control characters as <c>\uXXXX</c>, so a path or name stays one token.</summary>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is ' ' or '\\' or ':' || char.IsControl(c))
                sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            else
                sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>The inverse of <see cref="Escape"/>, or null when an escape is malformed.</summary>
    public static string? Unescape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\')
            {
                sb.Append(text[i]);
                continue;
            }

            if (i + 5 >= text.Length)
                return null;
            if (text[i + 1] != 'u' || !int.TryParse(text.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                return null;
            sb.Append((char)code);
            i += 5;
        }

        return sb.ToString();
    }

    private static bool IsHash(string value) =>
        value.Length == HashLength && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
