using System.Text.RegularExpressions;

namespace DocGraph.Core;

/// <summary>The default <c>type</c> for an existing file, by where it lives. A repo can override it with <c>typeRules</c>.</summary>
public static partial class TypeConvention
{
    public static string Of(string path)
    {
        if (AdrFolder().IsMatch(path))
            return "adr";

        var spec = SpecFolder().Match(path);
        if (spec.Success)
        {
            var kind = spec.Groups[1].Value; // feature | service
            return spec.Groups[2].Value switch
            {
                "spec" => $"{kind}-spec",
                "adr" => $"{kind}-adr",
                _ => "guide",
            };
        }

        if (path.Contains("docs/explorations/", StringComparison.Ordinal))
            return "exploration";
        if (path.Contains("docs/templates/", StringComparison.Ordinal))
            return "template";
        if (Path.GetFileName(path).Equals("INDEX.md", StringComparison.OrdinalIgnoreCase))
            return "index";
        if (path.StartsWith("deploy/", StringComparison.Ordinal) || path.StartsWith("scripts/", StringComparison.Ordinal))
            return "runbook";

        return "guide";
    }

    /// <summary>Which type keeps a contested id: lower wins. Decision records and specs are what people cite.</summary>
    public static int Priority(string type) =>
        type switch
        {
            "adr" => 0,
            "feature-spec" or "service-spec" => 1,
            "feature-adr" or "service-adr" => 2,
            "runbook" or "index" => 3,
            "guide" => 4,
            "exploration" => 5,
            _ => 6,
        };

    [GeneratedRegex(@"(?:^|/)docs/adr/[^/]+\.md$")]
    private static partial Regex AdrFolder();

    [GeneratedRegex(@"(?:^|/)(feature|service)-specs/[^/]+/([^/]+)\.md$")]
    private static partial Regex SpecFolder();
}
