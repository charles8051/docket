using System.Text.Json;

namespace Docket.Core;

/// <summary>
/// The repo's <c>.docket.json</c>. Every field is optional. Each exemption carries its reason, so the file explains
/// itself.
/// <code>
/// {
///   "requireFrontmatter": true,
///   "baseline": ".docket-baseline.txt",
///   "frontmatterExempt": [ { "path": ".claude/", "reason": "..." } ],
///   "typeRules": [ { "path": "handbook/", "type": "guide" } ],
///   "types": { "adr": { "decisions": true }, "guide": {} },
///   "citations": [ "src/", "tests/" ],
///   "reviewed": ".docket-reviewed.txt"
/// }
/// </code>
/// </summary>
public sealed record DocketConfig(
    bool RequireFrontmatter,
    string? Baseline,
    IReadOnlyList<DocketConfig.Exemption> FrontmatterExempt,
    IReadOnlyList<TypeRule> TypeRules,
    IReadOnlyDictionary<string, TypeSpec>? Types = null,
    IReadOnlyList<string>? Citations = null,
    string? Reviewed = null
)
{
    public const string FileName = ".docket.json";

    public sealed record Exemption(string Path, string Reason);

    public static readonly DocketConfig Empty = new(false, null, [], []);

    /// <param name="forceRequireFrontmatter">The CLI flag. It can turn the requirement on, never off.</param>
    public CheckOptions ToOptions(bool forceRequireFrontmatter = false) =>
        new(RequireFrontmatter || forceRequireFrontmatter, FrontmatterExempt.Select(e => e.Path).ToList(), TypeRules, Types, Citations);

    /// <exception cref="FormatException">
    /// The JSON is malformed, an exemption has no path or no reason, a declared type name is not kebab-case, or a type
    /// rule names a type the repo does not have, a citations path is blank, or <c>reviewed</c> leaves the repository.
    /// </exception>
    public static DocketConfig Parse(string json)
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

        // A repo that declares types replaces the default list rather than adding to it, so it says exactly which kinds
        // of document it has. An empty declaration is a mistake, not a request for no types.
        Dictionary<string, TypeSpec>? types = null;
        if (raw?.Types is { } declared)
        {
            if (declared.Count == 0)
                throw new FormatException($"{FileName}: `types` is empty; omit it to use the defaults");
            types = new Dictionary<string, TypeSpec>(StringComparer.Ordinal);
            foreach (var (name, spec) in declared)
            {
                if (!Schema.IsDocId(name))
                    throw new FormatException($"{FileName}: type name `{name}` is not lowercase kebab-case");
                types[name] = new TypeSpec(spec?.Decisions ?? false);
            }
        }

        var known = (IReadOnlyDictionary<string, TypeSpec>?)types ?? Schema.DefaultTypes;
        var rules = new List<TypeRule>();
        foreach (var r in raw?.TypeRules ?? [])
        {
            if (string.IsNullOrWhiteSpace(r.Path) || string.IsNullOrWhiteSpace(r.Type))
                throw new FormatException($"{FileName}: every typeRules entry needs a path and a type");
            if (!known.ContainsKey(r.Type))
                throw new FormatException($"{FileName}: typeRules type `{r.Type}` is not one of {string.Join(", ", known.Keys)}");
            rules.Add(new TypeRule(r.Path, r.Type));
        }

        List<string>? citations = raw?.Citations is null ? null : [];
        foreach (var c in raw?.Citations ?? [])
        {
            if (string.IsNullOrWhiteSpace(c))
                throw new FormatException($"{FileName}: every citations entry needs a path");
            citations!.Add(c);
        }

        var baseline = string.IsNullOrWhiteSpace(raw?.Baseline) ? null : raw!.Baseline;
        var reviewed = string.IsNullOrWhiteSpace(raw?.Reviewed) ? null : raw!.Reviewed;
        // audit writes this file, so it must name a place inside the repository.
        if (reviewed is not null && !IsInsideRepo(reviewed))
            throw new FormatException($"{FileName}: `reviewed` must be a path inside the repository, without `..`");
        return new DocketConfig(raw?.RequireFrontmatter ?? false, baseline, exempt, rules, types, citations, reviewed);
    }

    /// <summary>Whether <paramref name="path"/> is relative and has no <c>..</c> segment, so it stays under the root it
    /// is joined to. Symbolic links are the shell's to check.</summary>
    public static bool IsInsideRepo(string path) =>
        !Path.IsPathRooted(path)
        && !path.StartsWith('/') && !path.StartsWith('\\')
        && !(path.Length >= 2 && path[1] == ':')
        && path.Split('/', '\\').All(segment => segment != "..")
        && path.Split('/', '\\').Any(segment => segment.Length > 0 && segment != ".");

    private sealed record Raw(
        bool? RequireFrontmatter,
        string? Baseline,
        List<RawExemption>? FrontmatterExempt,
        List<RawRule>? TypeRules,
        Dictionary<string, RawType?>? Types,
        List<string?>? Citations,
        string? Reviewed
    );

    private sealed record RawType(bool? Decisions);

    private sealed record RawExemption(string? Path, string? Reason);

    private sealed record RawRule(string? Path, string? Type);
}
