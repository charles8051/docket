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
        var sources = repoFiles
            .Where(options.IsCited)
            .Order(StringComparer.Ordinal)
            .Select(path => (Path: path, Text: read(path)))
            .ToList();
        var citations = sources.SelectMany(s => Citations.Scan(s.Path, s.Text)).ToList();
        var bareNumbers = sources.SelectMany(s => Citations.BareNumbers(s.Path, s.Text)).ToList();
        return GraphBuilder.Build(docs, known, options, citations, bareNumbers);
    }

    public static bool IsMarkdown(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
}
