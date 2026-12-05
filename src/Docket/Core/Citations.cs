using System.Text.RegularExpressions;

namespace Docket.Core;

/// <summary>
/// Finds <c>[[ref]]</c> citations in a source file. A citation is a <c>[[ref]]</c> in a comment: after the first comment
/// marker on its line (<c>//</c>, <c>/*</c>, <c>#</c>, <c>--</c>, <c>&lt;!--</c>), or on a line that starts with
/// <c>*</c>, as inside a block comment. A marker inside a string quoted with <c>"</c>, <c>'</c> or a backtick does not
/// count. Text in brackets that is
/// not shaped like a ref is not a citation. Pure.
/// </summary>
public static partial class Citations
{
    private static readonly string[] Markers = ["//", "/*", "#", "--", "<!--"];

    public static IReadOnlyList<Citation> Scan(string path, string text)
    {
        // A NUL means a binary file, which has no comments to read.
        if (text.Contains('\0', StringComparison.Ordinal))
            return [];

        var citations = new List<Citation>();
        // A lone CR ends a line too, as in an editor, or a comment would run on into the code after it.
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var start = CommentStart(line);
            if (start < 0)
                continue;
            foreach (Match m in Bracketed().Matches(line, start))
            {
                var target = m.Groups[1].Value.Trim();
                if (Schema.IsRef(target))
                    citations.Add(new Citation(path, i + 1, target));
            }
        }

        return citations;
    }

    /// <summary>
    /// <paramref name="line"/> with the citations <see cref="Scan"/> finds on it removed. A <c>[[...]]</c> in code or in a
    /// string, or one that is not shaped like a ref, stays.
    /// </summary>
    public static string WithoutCitations(string line)
    {
        var start = CommentStart(line);
        if (start < 0)
            return line;
        return line[..start] + Bracketed().Replace(line[start..], m => Schema.IsRef(m.Groups[1].Value.Trim()) ? "" : m.Value);
    }

    /// <summary>
    /// The bare numbers written right after a citation of a decision, joined to it by <c>,</c>, <c>+</c>, <c>&amp;</c>,
    /// <c>/</c> or <c>and</c>: <c>[[doc/D4]] + 15</c>, or <c>[[doc/D3]], 4 and 5</c>. Each reads as a decision of the
    /// cited doc. A citation that ends its line with nothing after it but a joiner continues on the next comment line.
    /// A number must stand alone: <c>and 2 others</c>, <c>, 2026-08-03</c> or <c>+ 2.5</c> is not one. Pure.
    /// </summary>
    public static IReadOnlyList<BareDecisionNumber> BareNumbers(string path, string text)
    {
        if (text.Contains('\0', StringComparison.Ordinal))
            return [];

        var found = new List<BareDecisionNumber>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var start = CommentStart(line);
            if (start < 0)
                continue;
            foreach (Match m in Bracketed().Matches(line, start))
            {
                var target = m.Groups[1].Value.Trim();
                if (!Schema.IsRef(target) || Schema.SplitRef(target).Decision is null)
                    continue;

                var rest = line[(m.Index + m.Length)..];
                if (DanglingJoiner().IsMatch(rest) && i + 1 < lines.Length && CommentStart(lines[i + 1]) is var next and >= 0)
                    rest = rest.TrimEnd() + " " + CommentBody(lines[i + 1], next);

                var run = Trailing().Match(rest);
                if (!run.Success)
                    continue;
                var docId = Schema.SplitRef(target).DocId;
                foreach (Capture n in run.Groups[1].Captures)
                {
                    if (int.TryParse(n.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
                        found.Add(new BareDecisionNumber(path, i + 1, docId, number, (m.Value + run.Value).Trim()));
                }
            }
        }

        return found;
    }

    /// <summary>The text of a comment line after its marker, or after a leading <c>*</c>.</summary>
    private static string CommentBody(string line, int start)
    {
        var body = line[start..].TrimStart();
        foreach (var marker in Markers.Append("*").OrderByDescending(m => m.Length))
        {
            if (body.StartsWith(marker, StringComparison.Ordinal))
                return body[marker.Length..].TrimStart('/', '*', '!', ' ', '\t');
        }

        return body;
    }

    /// <summary>Where the comment on <paramref name="line"/> starts, or -1 when it has none.</summary>
    private static int CommentStart(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith('*'))
            return line.Length - trimmed.Length;

        // A marker inside a quoted string, such as the `//` in "https://...", does not start a comment. A quote that never
        // closes, such as a Rust lifetime, hides the rest of the line: a missed citation is safer than a false error.
        char? quote = null;
        for (var i = 0; i < line.Length; i++)
        {
            if (quote is { } q)
            {
                if (line[i] == '\\')
                    i++;
                else if (line[i] == q)
                    quote = null;
                continue;
            }

            if (line[i] is '"' or '\'' or '`')
                quote = line[i];
            else if (Markers.Any(m => line.AsSpan(i).StartsWith(m, StringComparison.Ordinal)))
                return i;
        }

        return -1;
    }

    [GeneratedRegex(@"\[\[([^\[\]\r\n]+)\]\]", RegexOptions.CultureInvariant)]
    private static partial Regex Bracketed();

    // At most six digits: a decision number is 0 to 999999 (DK032), so a longer number names no decision.
    // A joiner, then a number that ends at the end of the text, at a comment closer, at one of , ; . : ) ] } ! ?, or at
    // another joiner. docs/spec.md lists the same set. A `.` or `:` followed by a digit continues the number (`2.5`, `2:30`), so it is not a decision.
    [GeneratedRegex(@"^(?:\s*(?:,|\+|&|/|\band\b)\s*D?(\d{1,6})(?=\s*(?:$|\*/|-->|[,;)\]}!?]|[.:](?!\d)|\+|&|/|\band\b)))+", RegexOptions.CultureInvariant)]
    private static partial Regex Trailing();

    [GeneratedRegex(@"^\s*(?:,|\+|&|/|\band)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex DanglingJoiner();
}
