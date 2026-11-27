using System.Text;
using System.Text.RegularExpressions;

namespace DocGraph.Core;

/// <summary>
/// The ids the spec assigns to existing files. Used for a provisional id when a doc has no frontmatter, and by the
/// migration to write the frontmatter.
/// </summary>
public static partial class IdConvention
{
    public static string Derive(string path)
    {
        var adr = NumberedAdr().Match(path);
        if (adr.Success)
            return $"adr-{adr.Groups[1].Value}";

        var spec = SpecFolder().Match(path);
        if (spec.Success)
        {
            var slug = Kebab(spec.Groups[1].Value);
            var stem = Kebab(spec.Groups[2].Value);
            return stem switch
            {
                "spec" => slug,
                "adr" => $"{slug}-adr",
                _ => $"{slug}-{stem}",
            };
        }

        var segments = path.Split('/');
        var file = Path.GetFileNameWithoutExtension(segments[^1]);
        if (file.Equals("README", StringComparison.OrdinalIgnoreCase) || file.Equals("INDEX", StringComparison.OrdinalIgnoreCase))
            return segments.Length > 1 ? $"{Kebab(segments[^2])}-{Kebab(file)}" : Kebab(file);

        return Kebab(file);
    }

    /// <summary>The fallback when two derived ids collide: the whole path, kebab-cased.</summary>
    public static string FromFullPath(string path) => Kebab(Path.ChangeExtension(path, null) ?? path);

    public static string Kebab(string value)
    {
        var sb = new StringBuilder(value.Length);
        var lastHyphen = true;
        foreach (var ch in value.ToLowerInvariant())
        {
            if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                sb.Append(ch);
                lastHyphen = false;
            }
            else if (!lastHyphen)
            {
                sb.Append('-');
                lastHyphen = true;
            }
        }

        return sb.ToString().TrimEnd('-');
    }

    [GeneratedRegex(@"(?:^|/)docs/adr/(\d{4})-[^/]*\.md$")]
    private static partial Regex NumberedAdr();

    [GeneratedRegex(@"(?:^|/)(?:feature|service)-specs/([^/]+)/([^/]+)\.md$")]
    private static partial Regex SpecFolder();
}
