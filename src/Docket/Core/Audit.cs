using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Docket.Core;

/// <summary>
/// The pure half of the prose drift audit (exploration <c>prose-drift-audit</c>, layer 2): pairs each citation with the
/// text of the decision it names and the code around it, writes the question for a model, and reads its answer. The
/// shell owns the model call. Pure.
/// </summary>
public static partial class Audit
{
    /// <param name="DecisionText">The decision's heading and body, as written in its doc.</param>
    /// <param name="Code">The lines around the citation, numbered, with the cited line marked.</param>
    public sealed record Pair(Citation Citation, DecisionNode Decision, string DocPath, string DecisionText, string Code, int HeadingLine = 0);

    public enum Agreement { Agrees, Drifted, Unsure }

    /// <param name="Confidence">The model's stated confidence in <paramref name="Agreement"/>, 0 to 1.</param>
    public sealed record Verdict(Agreement Agreement, double Confidence, string Explanation);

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

    public const string SystemPrompt = """
        You audit whether source code still does what a written design decision says.
        You are given one decision from a design document and a window of the source file that cites it. The citing
        line is marked with >>. Judge only the behaviour the decision describes. Ignore style, naming and anything the
        decision does not mention. The window may cut off code; if the evidence is outside it, answer "unsure".
        Answer with one JSON object and nothing else:
        {"verdict": "agrees" | "drifted" | "unsure", "confidence": <number 0 to 1>, "explanation": "<one or two sentences>"}
        "drifted" means the code visibly contradicts the decision, or no longer does what the decision requires.
        """;

    public static string UserPrompt(Pair pair) => $"""
        Decision {pair.Decision.Id}, from {pair.DocPath}:

        {pair.DecisionText}

        Code from {pair.Citation.Path}, which cites [[{pair.Citation.Target}]] on line {pair.Citation.Line}:

        {pair.Code}
        """;

    /// <summary>
    /// Reads the model's reply. A reply that is not the JSON asked for, perhaps wrapped in a code fence, is
    /// <see cref="Agreement.Unsure"/> with confidence 0, and its text becomes the explanation.
    /// </summary>
    public static Verdict ParseVerdict(string reply)
    {
        if (JsonRoot(reply) is not { } root)
            return new Verdict(Agreement.Unsure, 0, $"unreadable reply: {Shorten(reply.Trim(), 200)}");
        var agreement = (root.TryGetProperty("verdict", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null)?.Trim().ToLowerInvariant() switch
        {
            "agrees" => Agreement.Agrees,
            "drifted" => Agreement.Drifted,
            _ => Agreement.Unsure,
        };
        return new Verdict(agreement, Confidence(root), Explanation(root));
    }

    /// <summary>Which of two decisions a piece of code carries out, as the model judged it.</summary>
    public enum Follows { Cited, Other, Both, Neither, Unsure }

    /// <param name="Confidence">The model's stated confidence in <paramref name="Follows"/>, 0 to 1.</param>
    public sealed record CitationVerdict(Follows Follows, double Confidence, string Explanation);

    public const string CitationSystemPrompt = """
        You check whether a citation in a source file names the right design decision.
        You are given a window of a source file, two decisions from the same design document, and which of them the
        citation names. The citing line is marked with >>. A citation backs the statement it sits in: the sentence or
        clause of the comment around it, or the code that comment describes. Decide which decision backs that
        statement. Do not judge what the rest of the file is about.
        Answer with one JSON object and nothing else:
        {"follows": "cited" | "other" | "both" | "neither", "confidence": <number 0 to 1>, "explanation": "<one or two sentences>"}
        "other" means the other decision backs the statement and the cited one does not. "both" means both back it.
        """;

    /// <summary>The question for a citation the embedder placed closer to a sibling decision than to its own.</summary>
    public static string CitationUserPrompt(CitationFit.Fit fit, string code) => $"""
        Code from {fit.Citation.Path}, which cites [[{fit.Cited.Decision.Id}]] on line {fit.Citation.Line}:

        {code}

        Cited decision, {fit.Cited.Decision.Id}:

        {fit.Cited.Text}

        Other decision, {fit.BestSibling?.Decision.Id}:

        {fit.BestSibling?.Text}
        """;

    /// <summary>Reads the reply to <see cref="CitationUserPrompt"/>. Anything else is <see cref="Follows.Unsure"/>.</summary>
    public static CitationVerdict ParseCitationVerdict(string reply)
    {
        if (JsonRoot(reply) is not { } r)
            return new CitationVerdict(Follows.Unsure, 0, $"unreadable reply: {Shorten(reply.Trim(), 200)}");
        var follows = (r.TryGetProperty("follows", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null)?.Trim().ToLowerInvariant() switch
        {
            "cited" => Follows.Cited,
            "other" => Follows.Other,
            "both" => Follows.Both,
            "neither" => Follows.Neither,
            _ => Follows.Unsure,
        };
        return new CitationVerdict(follows, Confidence(r), Explanation(r));
    }

    /// <summary>A citation finding: the decision cited, the one the model says backs the statement instead, and why.</summary>
    public static string RenderCitation(CitationFit.Fit fit, CitationVerdict verdict)
    {
        var conf = verdict.Confidence.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var line = $"{fit.Citation.Path}:{fit.Citation.Line}: CITE ({conf}) {fit.Cited.Decision.Id} -> {fit.BestSibling?.Decision.Id} \"{fit.BestSibling?.Decision.Title}\"";
        return verdict.Explanation.Length == 0 ? line : $"{line}\n    {verdict.Explanation}";
    }

    /// <summary>Whether a reply to <see cref="UserPrompt"/> holds the object asked for, with a known verdict. Only such
    /// a reply is worth keeping.</summary>
    public static bool IsVerdictReply(string reply) => HasAnswer(reply, "verdict", "agrees", "drifted", "unsure");

    /// <summary>Whether a reply to <see cref="CitationUserPrompt"/> holds the object asked for, with a known answer.</summary>
    public static bool IsCitationReply(string reply) => HasAnswer(reply, "follows", "cited", "other", "both", "neither");

    private static bool HasAnswer(string reply, string field, params string[] allowed) =>
        JsonRoot(reply) is { } root
        && root.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String
        && allowed.Contains(v.GetString()!.Trim().ToLowerInvariant())
        && root.TryGetProperty("confidence", out var c) && c.ValueKind == JsonValueKind.Number;

    /// <summary>The first JSON object in a reply, perhaps wrapped in prose or a code fence, or null.</summary>
    private static JsonElement? JsonRoot(string reply)
    {
        var text = reply.Trim();
        var open = text.IndexOf('{', StringComparison.Ordinal);
        var close = text.LastIndexOf('}');
        if (open < 0 || close <= open)
            return null;
        try
        {
            using var json = JsonDocument.Parse(text[open..(close + 1)]);
            return json.RootElement.ValueKind == JsonValueKind.Object ? json.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static double Confidence(JsonElement root) =>
        root.TryGetProperty("confidence", out var c) && c.ValueKind == JsonValueKind.Number ? Math.Clamp(c.GetDouble(), 0, 1) : 0;

    private static string Explanation(JsonElement root) =>
        root.TryGetProperty("explanation", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()!.Trim() : "";

    /// <summary>One line per pair, then the explanation indented under it.</summary>
    public static string Render(Pair pair, Verdict verdict)
    {
        var label = verdict.Agreement switch
        {
            Agreement.Agrees => "agrees",
            Agreement.Drifted => "DRIFTED",
            _ => "unsure",
        };
        var conf = verdict.Confidence.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var line = $"{pair.Citation.Path}:{pair.Citation.Line}: {label} ({conf}) {pair.Decision.Id} \"{pair.Decision.Title}\"";
        return verdict.Explanation.Length == 0 ? line : $"{line}\n    {verdict.Explanation}";
    }

    private static string[] SplitLines(string text) =>
        (text.StartsWith('﻿') ? text[1..] : text).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');

    private static int? HeadingLevel(string line)
    {
        var m = AtxHeading().Match(line);
        return m.Success ? m.Groups[1].Length : null;
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex FenceLine();

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"^ {0,3}#{1,6}\s+(?:§?\s*\d+\s*[—–:.\-]\s*)?Decision\s+\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DecisionLine();
}
