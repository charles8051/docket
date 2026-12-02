using System.Text.RegularExpressions;

namespace Docket.Bench.Core;

/// <summary>The setups a task runs in. See docs/explorations/effectiveness-benchmark.md.</summary>
public enum Arm
{
    /// <summary>No docs, no citations, no docket.</summary>
    A,

    /// <summary>Docs, no citations, no docket.</summary>
    B,

    /// <summary>Docs, citations and docket.</summary>
    C,

    /// <summary>As C. The shell also feeds docket's output back to the agent once.</summary>
    D,
}

public static partial class Arms
{
    public const string Instructions = "AGENTS.md";

    /// <summary>
    /// The fixture as an agent in <paramref name="arm"/> sees it. <paramref name="fixture"/> maps repo-relative paths to
    /// text and is the fixture as authored, which is arm C. <paramref name="instructions"/> becomes <c>AGENTS.md</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Prepare(IReadOnlyDictionary<string, string> fixture, Arm arm, string instructions)
    {
        var withDocket = arm is Arm.C or Arm.D;
        var withDocs = arm != Arm.A;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, text) in fixture)
        {
            if (!withDocket && path is ".docket.json" or "dotnet-tools.json")
                continue;
            if (!withDocs && path.StartsWith("docs/", StringComparison.Ordinal))
                continue;
            result[path] = withDocket || path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? text : StripCitations(text);
        }

        result[Instructions] = instructions;
        return result;
    }

    /// <summary>
    /// Removes <c>// [[ref]]</c> comments: a line that holds only citations goes, and a citation after code is cut from
    /// its line. Line endings are kept.
    /// </summary>
    public static string StripCitations(string text)
    {
        text = CitationLine().Replace(text, "");
        return TrailingCitation().Replace(text, "");
    }

    [GeneratedRegex(@"^[ \t]*//[ \t]*(?:\[\[[^\]\r\n]+\]\][ \t]*)+(?:\r\n|\n|\r|$)", RegexOptions.Multiline)]
    private static partial Regex CitationLine();

    [GeneratedRegex(@"[ \t]*//[ \t]*(?:\[\[[^\]\r\n]+\]\][ \t]*)+(?=\r\n|\n|\r|$)", RegexOptions.Multiline)]
    private static partial Regex TrailingCitation();
}
