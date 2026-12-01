namespace Docket.Core;

/// <summary>
/// Why a piece of code is the way it is: the decisions it cites, what each says now, and what replaced it. Pure.
/// </summary>
public static class Why
{
    /// <param name="Decision">The cited decision, or null when the citation names a whole doc or nothing.</param>
    /// <param name="Doc">The cited doc, or the doc that holds <paramref name="Decision"/>. Null when nothing resolves.</param>
    /// <param name="Successors">The chain of decisions that replaced <paramref name="Decision"/>, oldest first.</param>
    /// <param name="Dangling">The chain ends in a <c>Superseded-by:</c> reference that names nothing.</param>
    public sealed record Explanation(
        Citation Citation,
        DocNode? Doc,
        DecisionNode? Decision,
        IReadOnlyList<DecisionNode> Successors,
        bool Dangling = false
    );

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
            var successors = decision is null ? [] : Successors(decision, decisions);
            var end = successors.Count > 0 ? successors[^1].SupersededBy : decision?.SupersededBy;
            var dangling = end is not null && !decisions.ContainsKey(end) && !docs.ContainsKey(end);
            result.Add(new Explanation(citation, doc, decision, successors, dangling));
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

        // The chain stops at a live decision, at a reference that is not a decision (a whole doc, or nothing), or where it
        // loops. Only the first is a decision that is in force.
        var last = e.Successors.Count > 0 ? e.Successors[^1] : e.Decision;
        var now = last.SupersededBy switch
        {
            null => $"now {last.Id} {Quote(last.Title)}",
            var next when next == e.Decision.Id || e.Successors.Any(s => s.Id == next) => $"the chain loops back to {next}",
            var next when e.Dangling => $"the chain ends at {next}, which names nothing",
            var next => $"now {next}",
        };
        return $"{line}\n    superseded; {now}".TrimEnd();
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
