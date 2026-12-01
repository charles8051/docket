namespace Docket.Core;

/// <summary>Which decisions code cites. Pure.</summary>
public static class Coverage
{
    /// <summary>
    /// The live decisions: not superseded, and in a doc whose type may hold decisions. With <paramref name="statuses"/>
    /// non-empty, only those in docs whose <c>status</c> is one of them, ignoring case. Ordered by doc path, then number.
    /// </summary>
    public static IReadOnlyList<(DocNode Doc, DecisionNode Decision)> Live(DocGraph graph, IReadOnlyCollection<string> statuses)
    {
        var docs = new Dictionary<string, DocNode>(StringComparer.Ordinal);
        foreach (var doc in graph.Docs)
            docs.TryAdd(doc.Id, doc);

        return graph
            .Decisions.Where(d => d.SupersededBy is null && !d.Misplaced)
            .Select(d => (Doc: docs[d.DocId], Decision: d))
            .Where(p => statuses.Count == 0 || (p.Doc.Status is { } s && statuses.Contains(s, StringComparer.OrdinalIgnoreCase)))
            .OrderBy(p => p.Doc.Path, StringComparer.Ordinal)
            .ThenBy(p => p.Decision.Number)
            .ToList();
    }

    /// <summary>The <see cref="Live"/> decisions no code cites. A citation of the whole doc does not count for its decisions.</summary>
    public static IReadOnlyList<(DocNode Doc, DecisionNode Decision)> Uncited(DocGraph graph, IReadOnlyCollection<string> statuses) =>
        Live(graph, statuses).Where(p => p.Decision.CitedBy.Count == 0).ToList();

    /// <summary>One line per decision: where it is, its id, its title and its doc's status.</summary>
    public static string Render(DocNode doc, DecisionNode decision)
    {
        var title = decision.Title.Length == 0 ? "" : $" \"{decision.Title}\"";
        var status = doc.Status is { } s ? $" ({s})" : "";
        return $"{doc.Path}: {decision.Id}{title}{status}";
    }
}
