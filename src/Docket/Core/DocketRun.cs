namespace Docket.Core;

/// <summary>The whole check as one pure call: files in, graph out. The shell and the CI gate both call this.</summary>
public static class DocketRun
{
    /// <param name="repoFiles">Every tracked file, repo-relative, forward slashes.</param>
    /// <param name="read">
    /// Returns the text of a tracked file: every markdown file, and every file <see cref="CheckOptions.IsCited"/> names.
    /// Supplied by the shell.
    /// </param>
    public static DocGraph Check(IReadOnlyCollection<string> repoFiles, Func<string, string> read, CheckOptions options)
    {
        var known = new HashSet<string>(repoFiles, StringComparer.Ordinal);
        var docs = repoFiles
            .Where(IsMarkdown)
            .Order(StringComparer.Ordinal)
            .Select(path => DocParser.Parse(new SourceDoc(path, read(path))))
            .ToList();
        var citations = repoFiles
            .Where(options.IsCited)
            .Order(StringComparer.Ordinal)
            .SelectMany(path => Citations.Scan(path, read(path)))
            .ToList();
        return GraphBuilder.Build(docs, known, options, citations);
    }

    public static bool IsMarkdown(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
}
