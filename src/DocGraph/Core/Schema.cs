using System.Text.RegularExpressions;

namespace DocGraph.Core;

/// <summary>The closed vocabularies and the id rules from the spec.</summary>
public static partial class Schema
{
    public static readonly IReadOnlySet<string> Types = new HashSet<string>(StringComparer.Ordinal)
    {
        "adr",
        "feature-spec",
        "feature-adr",
        "service-spec",
        "service-adr",
        "exploration",
        "runbook",
        "guide",
        "index",
        "template",
    };

    public static readonly IReadOnlySet<string> Relations = new HashSet<string>(StringComparer.Ordinal)
    {
        "supersedes",
        "implements",
        "depends-on",
        "related",
    };

    /// <summary>A document id: lowercase kebab-case. Hyphens separate non-empty segments.</summary>
    public static bool IsDocId(string id) => DocIdPattern().IsMatch(id);

    /// <summary>A document id, or a document id followed by <c>/D&lt;N&gt;</c> with N from 1 to 999999.</summary>
    public static bool IsRef(string target) => RefPattern().IsMatch(target);

    public static string DecisionId(string docId, int number) => $"{docId}/D{number}";

    /// <summary>Splits <c>doc/D3</c> into <c>("doc", 3)</c>, or <c>doc</c> into <c>("doc", null)</c>.</summary>
    public static (string DocId, int? Decision) SplitRef(string target)
    {
        var slash = target.IndexOf("/D", StringComparison.Ordinal);
        return slash < 0 ? (target, null) : (target[..slash], int.Parse(target[(slash + 2)..]));
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex DocIdPattern();

    // The decision number is bounded so SplitRef can always parse it.
    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*(/D[1-9][0-9]{0,5})?$")]
    private static partial Regex RefPattern();
}
