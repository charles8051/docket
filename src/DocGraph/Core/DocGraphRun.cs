namespace DocGraph.Core;

/// <summary>The whole check as one pure call: files in, graph out. The shell and the CI gate both call this.</summary>
public static class DocGraphRun
{
    /// <param name="repoFiles">Every tracked file, repo-relative, forward slashes.</param>
    /// <param name="readMarkdown">Returns the text of a tracked markdown file. Supplied by the shell.</param>
    public static DocGraph Check(IReadOnlyCollection<string> repoFiles, Func<string, string> readMarkdown, CheckOptions options)
    {
        var known = new HashSet<string>(repoFiles, StringComparer.Ordinal);
        var docs = repoFiles
            .Where(IsMarkdown)
            .Order(StringComparer.Ordinal)
            .Select(path => DocParser.Parse(new SourceDoc(path, readMarkdown(path))))
            .ToList();
        return GraphBuilder.Build(docs, known, options);
    }

    public static bool IsMarkdown(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
}
