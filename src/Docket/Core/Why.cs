namespace Docket.Core;

/// <summary>
/// Why a piece of code is the way it is: the decisions it cites, what each says now, and what replaced it. Pure.
/// </summary>
public static class Why
{
    /// <param name="Decision">The cited decision, or null when the citation names a whole doc or nothing.</param>
    /// <param name="Doc">The cited doc, or the doc that holds <paramref name="Decision"/>. Null when nothing resolves.</param>
    /// <param name="Successors">The chain of decisions that replaced <paramref name="Decision"/>, oldest first.</param>
    public sealed record Explanation(Citation Citation, DocNode? Doc, DecisionNode? Decision, IReadOnlyList<DecisionNode> Successors);

    public static IReadOnlyList<Explanation> Explain(DocGraph graph, IEnumerable<Citation> citations)
    {
        var docs = graph.Docs.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var decisions = graph.Decisions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var result = new List<Explanation>();
        foreach (var citation in citations)
        {
            var (docId, number) = Schema.SplitRef(citation.Target);
            var doc = docs.GetValueOrDefault(docId);
            var decision = number is null ? null : decisions.GetValueOrDefault(citation.Target);
            result.Add(new Explanation(citation, doc, decision, decision is null ? [] : Successors(decision, decisions)));
        }

        return result;
    }

    /// <summary>One line per citation, for a person or an agent reading the terminal.</summary>
    public static string Render(Explanation e)
    {
        var at = $"{e.Citation.Path}:{e.Citation.Line}";
        var target = e.Citation.Target;
        if (e.Doc is null)
            return $"{at}: {target}: names no document";

        var where = e.Doc.Status is { } status ? $"{e.Doc.Path}, {status}" : e.Doc.Path;
        if (Schema.SplitRef(target).Decision is not null && e.Decision is null)
            return $"{at}: {target}: {e.Doc.Path} has no such decision";
        if (e.Decision is null)
            return $"{at}: {target} ({where})";

        var line = $"{at}: {target} {Quote(e.Decision.Title)}({where})";
        if (e.Decision.SupersededBy is null)
            return line;

        // The live end of the chain, or the reference as written when it is a whole doc or does not resolve.
        var now = e.Successors.Count > 0 ? $"{e.Successors[^1].Id} {Quote(e.Successors[^1].Title)}" : e.Decision.SupersededBy;
        return $"{line}\n    superseded; now {now}".TrimEnd();
    }

    private static string Quote(string title) => title.Length == 0 ? "" : $"\"{title}\" ";

    /// <summary>Follows <c>Superseded-by:</c> until a live decision, a dangling reference, or a cycle.</summary>
    private static List<DecisionNode> Successors(DecisionNode decision, Dictionary<string, DecisionNode> decisions)
    {
        var chain = new List<DecisionNode>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { decision.Id };
        var current = decision;
        while (current.SupersededBy is { } next && decisions.TryGetValue(next, out var successor) && seen.Add(successor.Id))
        {
            chain.Add(successor);
            current = successor;
        }

        return chain;
    }
}
