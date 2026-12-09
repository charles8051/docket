using System.Text;
using System.Text.RegularExpressions;

namespace Docket.Core;

/// <summary>
/// Pairs each citation with the text of the decision it names and the code around it, for someone to read one against
/// the other. Pure.
/// </summary>
public static partial class Audit
{
    /// <param name="DecisionText">The decision's heading and body, as written in its doc.</param>
    /// <param name="Code">The lines around the citation, numbered, with the cited line marked.</param>
    public sealed record Pair(Citation Citation, DecisionNode Decision, string DocPath, string DecisionText, string Code, int HeadingLine = 0);

    /// <summary>Lines of code shown before and after the cited line.</summary>
    public const int Before = 15;

    public const int After = 40;

    /// <summary>
    /// One pair per citation of a live decision. A citation of a whole doc, of nothing, or of a superseded decision
    /// is not audited: the first two have no decision text, and the last is already a <c>docket check</c> warning.
    /// </summary>
    public static IReadOnlyList<Pair> Pairs(DocGraph graph, IEnumerable<Citation> citations, Func<string, string> read)
    {
        var docs = graph.Docs.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var decisions = graph.Decisions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var parsed = new Dictionary<string, (string[] Lines, IReadOnlyList<DecisionHeading> Headings)>(StringComparer.Ordinal);
        var sources = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var pairs = new List<Pair>();
        foreach (var c in citations)
        {
            if (!decisions.TryGetValue(c.Target, out var decision) || decision.SupersededBy is not null)
                continue;
            if (!docs.TryGetValue(decision.DocId, out var doc))
                continue;

            if (!parsed.TryGetValue(doc.Path, out var p))
            {
                var text = read(doc.Path);
                p = (SplitLines(text), DocParser.Parse(new SourceDoc(doc.Path, text)).Decisions);
                parsed[doc.Path] = p;
            }

            var heading = p.Headings.FirstOrDefault(h => h.Number == decision.Number);
            if (heading is null)
                continue;

            if (!sources.TryGetValue(c.Path, out var code))
            {
                code = SplitLines(read(c.Path));
                sources[c.Path] = code;
            }

            pairs.Add(new Pair(c, decision, doc.Path, DecisionText(p.Lines, heading.Line), CodeWindow(code, c.Line), heading.Line));
        }

        return pairs;
    }

    /// <summary>
    /// The decision's heading line and every line after it, up to the next heading at the same or a higher level, or
    /// the next decision heading. A <c>#</c> inside a fenced code block is not a heading.
    /// </summary>
    /// <param name="headingLine">The 1-based line of the decision heading.</param>
    public static string DecisionText(IReadOnlyList<string> lines, int headingLine)
    {
        var start = headingLine - 1;
        if (start < 0 || start >= lines.Count)
            return "";
        var level = HeadingLevel(lines[start]) ?? 6;
        var end = lines.Count;
        (char Char, int Length)? fence = null;
        for (var i = start + 1; i < lines.Count; i++)
        {
            var m = FenceLine().Match(lines[i]);
            if (fence is { } open)
            {
                // CommonMark: a closing fence uses the opening character, is at least as long, and carries no info string.
                if (m.Success && m.Groups[1].Value[0] == open.Char && m.Groups[1].Length >= open.Length && m.Groups[2].Value.Trim().Length == 0)
                    fence = null;
                continue;
            }

            if (m.Success && !(m.Groups[1].Value[0] == '`' && m.Groups[2].Value.Contains('`', StringComparison.Ordinal)))
            {
                fence = (m.Groups[1].Value[0], m.Groups[1].Length);
                continue;
            }

            if (HeadingLevel(lines[i]) is { } l && (l <= level || DecisionLine().IsMatch(lines[i])))
            {
                end = i;
                break;
            }
        }

        return string.Join('\n', lines.Skip(start).Take(end - start)).Trim();
    }

    /// <summary>
    /// <see cref="Before"/> lines before the cited line and <see cref="After"/> after it, each numbered, the cited line
    /// marked <c>&gt;&gt;</c>. A window, not the enclosing function: the core reads no language.
    /// </summary>
    public static string CodeWindow(IReadOnlyList<string> lines, int line)
    {
        var from = Math.Max(1, line - Before);
        var to = Math.Min(lines.Count, line + After);
        var width = to.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        var sb = new StringBuilder();
        for (var n = from; n <= to; n++)
            sb.Append(n == line ? ">> " : "   ").Append(n.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width)).Append(": ").Append(lines[n - 1]).Append('\n');
        return sb.ToString().TrimEnd('\n');
    }

    private static string[] SplitLines(string text) =>
        (text.StartsWith('﻿') ? text[1..] : text).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');

    private static int? HeadingLevel(string line)
    {
        var m = AtxHeading().Match(line);
        return m.Success ? m.Groups[1].Length : null;
    }

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex FenceLine();

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"^ {0,3}#{1,6}\s+(?:§?\s*\d+\s*[—–:.\-]\s*)?Decision\s+\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DecisionLine();
}
