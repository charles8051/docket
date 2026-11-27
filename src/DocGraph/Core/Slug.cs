using System.Globalization;
using System.Text;

namespace DocGraph.Core;

/// <summary>GitHub's heading-anchor rule: lowercase, drop punctuation, spaces to hyphens.</summary>
public static class Slug
{
    public static string Of(string heading)
    {
        var sb = new StringBuilder(heading.Length);
        foreach (var ch in heading.Trim().ToLowerInvariant())
        {
            if (ch == ' ')
            {
                sb.Append('-');
                continue;
            }

            var category = char.GetUnicodeCategory(ch);
            var keep =
                ch == '-'
                || char.IsLetterOrDigit(ch)
                || category
                    is UnicodeCategory.NonSpacingMark
                        or UnicodeCategory.SpacingCombiningMark
                        or UnicodeCategory.EnclosingMark
                        or UnicodeCategory.ConnectorPunctuation;
            if (keep)
                sb.Append(ch);
        }

        return sb.ToString();
    }
}
