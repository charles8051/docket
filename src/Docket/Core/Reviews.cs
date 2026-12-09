using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Docket.Core;

/// <summary>
/// Citations someone has read against their decision. An entry names a citation without a line number and records
/// hashes of the code and decision text the reader read, so a review holds while those stay the same and expires when
/// either changes. Pure: the shell reads and writes the file.
/// </summary>
public static partial class Reviews
{
    /// <summary>What a reader may record about one citation.</summary>
    public static readonly IReadOnlyList<string> Verdicts = ["complies", "violates", "unsure"];

    /// <summary>One citation, with what a reader of it is shown.</summary>
    /// <param name="Code">Hash of the code window around the citation.</param>
    /// <param name="DecisionHash">Hash of the cited decision's text.</param>
    public sealed record Finding(string Path, string Decision, string Code, string DecisionHash)
    {
        /// <summary>The start of the entry's line. Two findings match when their keys are equal.</summary>
        public string Key => $"site::{Escape(Path)}::{Decision} code={Code} decision={DecisionHash}";
    }

    /// <summary>A recorded review.</summary>
    /// <param name="Verdict">One of <see cref="Verdicts"/>.</param>
    /// <param name="Rev">The commit the reviewer read. It does not affect matching.</param>
    public sealed record Entry(Finding Finding, string By, string Verdict, string Rev)
    {
        public string Line => $"{Finding.Key} verdict={Verdict} rev={Rev} by={Escape(By)}";
    }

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
    /// The entries from a reviewed file, the 1-based numbers of lines that are not entries, and how many lines the
    /// removed <c>cite</c> and <c>drift</c> checks wrote. Those are skipped, and the next write leaves them out.
    /// </summary>
    public static (IReadOnlyList<Entry> Entries, IReadOnlyList<int> Malformed, int Retired) Parse(string text)
    {
        var entries = new List<Entry>();
        var malformed = new List<int>();
        var retired = 0;
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.StartsWith("cite::", StringComparison.Ordinal) || line.StartsWith("drift::", StringComparison.Ordinal))
                retired++;
            else if (ParseLine(line) is { } entry)
                entries.Add(entry);
            else
                malformed.Add(i + 1);
        }

        return (entries, malformed, retired);
    }

    public static Entry? ParseLine(string line)
    {
        var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
            return null;
        var parts = tokens[0].Split("::");
        if (parts is not ["site", _, _])
            return null;

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in tokens.Skip(1))
        {
            var eq = token.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0 || !fields.TryAdd(token[..eq], token[(eq + 1)..]))
                return null;
        }

        string[] expected = ["code", "decision", "verdict", "rev", "by"];
        if (fields.Count != expected.Length || expected.Any(k => !fields.ContainsKey(k)))
            return null;
        // The rev is passed to git, so only a commit id is accepted.
        if (!IsHash(fields["code"]) || !IsHash(fields["decision"]) || !Verdicts.Contains(fields["verdict"]) || !IsCommit(fields["rev"]))
            return null;
        if (Unescape(parts[1]) is not { Length: > 0 } path || Unescape(fields["by"]) is not { Length: > 0 } by)
            return null;

        return new Entry(new Finding(path, parts[2], fields["code"], fields["decision"]), by, fields["verdict"], fields["rev"]);
    }

    /// <summary>
    /// The reviewed file for <paramref name="entries"/>, keeping the notes in <paramref name="previous"/>. A run of
    /// <c>#</c> lines directly above an entry is that entry's note and moves with it; it goes when the entry goes.
    /// Comments before the first entry, set off by a blank line, stay at the top. <paramref name="notes"/> gives new
    /// entries their notes, keyed by <see cref="Entry.Line"/>. Entries are written by path, then decision, so
    /// reviews of different sites change different lines.
    /// </summary>
    public static string Render(string? previous, IEnumerable<Entry> entries, IReadOnlyDictionary<string, string>? notes = null)
    {
        var (preamble, kept) = ReadComments(previous);

        var sb = new StringBuilder(Header);
        if (preamble.Count > 0)
            sb.Append(string.Concat(preamble.Select(l => l + "\n"))).Append('\n');
        var ordered = entries
            .OrderBy(e => e.Finding.Path, StringComparer.Ordinal)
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
