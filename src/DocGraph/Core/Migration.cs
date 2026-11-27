namespace DocGraph.Core;

/// <summary>Phase 2: writes frontmatter onto docs that have none. Pure: texts in, new texts out.</summary>
public static class Migration
{
    public sealed record Change(string Path, string Id, string Type, string NewText);

    public sealed record Skip(string Path, string Reason);

    public sealed record Plan(IReadOnlyList<Change> Changes, IReadOnlyList<Skip> Skipped);

    /// <summary>
    /// One change per non-exempt doc whose id is still provisional. The id is the one the graph already gave it, so
    /// every existing reference resolves the same way after the migration as before.
    /// </summary>
    public static Plan PlanFor(DocGraph graph, Func<string, string> readMarkdown, CheckOptions options)
    {
        var changes = new List<Change>();
        var skipped = new List<Skip>();
        foreach (var doc in graph.Docs.Where(d => d.Provisional && !options.IsExempt(d.Path)).OrderBy(d => d.Path, StringComparer.Ordinal))
        {
            var text = readMarkdown(doc.Path);
            if (text.StartsWith("---\n", StringComparison.Ordinal) || text.StartsWith("---\r\n", StringComparison.Ordinal))
            {
                // Another tool's frontmatter. Merging keys into it is a judgement call, not a mechanical one.
                skipped.Add(new Skip(doc.Path, "already has frontmatter that is not doc-graph's; add id and type by hand or exempt it"));
                continue;
            }

            var type = options.TypeOf(doc.Path);
            changes.Add(new Change(doc.Path, doc.Id, type, AddFrontmatter(text, doc.Id, type)));
        }

        return new Plan(changes, skipped);
    }

    public static string AddFrontmatter(string text, string id, string type) =>
        $"---\nid: {id}\ntype: {type}\n---\n\n{text}";
}
