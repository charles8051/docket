using System.Text.Json;

namespace DocGraph.Core;

/// <summary>
/// The repo's <c>.docgraph.json</c>. Every field is optional. Each exemption carries its reason, so the file explains
/// itself.
/// <code>
/// {
///   "requireFrontmatter": true,
///   "baseline": ".docgraph-baseline.txt",
///   "frontmatterExempt": [ { "path": ".claude/", "reason": "..." } ],
///   "typeRules": [ { "path": "handbook/", "type": "guide" } ]
/// }
/// </code>
/// </summary>
public sealed record DocGraphConfig(
    bool RequireFrontmatter,
    string? Baseline,
    IReadOnlyList<DocGraphConfig.Exemption> FrontmatterExempt,
    IReadOnlyList<TypeRule> TypeRules
)
{
    public const string FileName = ".docgraph.json";

    public sealed record Exemption(string Path, string Reason);

    public static readonly DocGraphConfig Empty = new(false, null, [], []);

    /// <param name="forceRequireFrontmatter">The CLI flag. It can turn the requirement on, never off.</param>
    public CheckOptions ToOptions(bool forceRequireFrontmatter = false) =>
        new(RequireFrontmatter || forceRequireFrontmatter, FrontmatterExempt.Select(e => e.Path).ToList(), TypeRules);

    /// <exception cref="FormatException">
    /// The JSON is malformed, an exemption has no path or no reason, or a type rule names an unknown type.
    /// </exception>
    public static DocGraphConfig Parse(string json)
    {
        Raw? raw;
        try
        {
            raw = JsonSerializer.Deserialize<Raw>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow });
        }
        catch (JsonException ex)
        {
            throw new FormatException($"{FileName} is not valid: {ex.Message}", ex);
        }

        var exempt = new List<Exemption>();
        foreach (var e in raw?.FrontmatterExempt ?? [])
        {
            if (string.IsNullOrWhiteSpace(e.Path) || string.IsNullOrWhiteSpace(e.Reason))
                throw new FormatException($"{FileName}: every frontmatterExempt entry needs a path and a reason");
            exempt.Add(new Exemption(e.Path, e.Reason));
        }

        var rules = new List<TypeRule>();
        foreach (var r in raw?.TypeRules ?? [])
        {
            if (string.IsNullOrWhiteSpace(r.Path) || string.IsNullOrWhiteSpace(r.Type))
                throw new FormatException($"{FileName}: every typeRules entry needs a path and a type");
            if (!Schema.Types.Contains(r.Type))
                throw new FormatException($"{FileName}: typeRules type `{r.Type}` is not one of {string.Join(", ", Schema.Types)}");
            rules.Add(new TypeRule(r.Path, r.Type));
        }

        var baseline = string.IsNullOrWhiteSpace(raw?.Baseline) ? null : raw!.Baseline;
        return new DocGraphConfig(raw?.RequireFrontmatter ?? false, baseline, exempt, rules);
    }

    private sealed record Raw(bool? RequireFrontmatter, string? Baseline, List<RawExemption>? FrontmatterExempt, List<RawRule>? TypeRules);

    private sealed record RawExemption(string? Path, string? Reason);

    private sealed record RawRule(string? Path, string? Type);
}
