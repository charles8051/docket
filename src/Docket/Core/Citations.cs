using System.Text.RegularExpressions;

namespace Docket.Core;

/// <summary>
/// Finds <c>[[ref]]</c> citations in a source file. A citation is a <c>[[ref]]</c> in a comment: after the first comment
/// marker on its line (<c>//</c>, <c>/*</c>, <c>#</c>, <c>--</c>, <c>&lt;!--</c>), or on a line that starts with
/// <c>*</c>, as inside a block comment. Text in brackets that is not shaped like a ref is not a citation. Pure.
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
        var lines = text.Split('\n');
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

        var start = -1;
        foreach (var marker in Markers)
        {
            var at = line.IndexOf(marker, StringComparison.Ordinal);
            if (at >= 0 && (start < 0 || at < start))
                start = at;
        }

        return start;
    }

    [GeneratedRegex(@"\[\[([^\[\]\r\n]+)\]\]", RegexOptions.CultureInvariant)]
    private static partial Regex Bracketed();
}
