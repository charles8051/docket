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
}
