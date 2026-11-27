namespace DocGraph.Core;

/// <summary>Resolves a link against the linking file, inside the repo. Pure string work, no filesystem.</summary>
public static class RepoPath
{
    /// <summary>
    /// The repo-relative path <paramref name="link"/> names from <paramref name="fromFile"/>, or null when it climbs
    /// above the repo root. A leading <c>/</c> is repo-root relative, as on GitHub. A trailing <c>/</c> is dropped.
    /// </summary>
    public static string? Resolve(string fromFile, string link)
    {
        var parts = new List<string>();
        if (!link.StartsWith('/'))
        {
            var dir = fromFile.LastIndexOf('/');
            if (dir > 0)
                parts.AddRange(fromFile[..dir].Split('/'));
        }

        foreach (var segment in link.Replace('\\', '/').Split('/'))
        {
            if (segment is "" or ".")
                continue;
            if (segment == "..")
            {
                if (parts.Count == 0)
                    return null;
                parts.RemoveAt(parts.Count - 1);
                continue;
            }

            parts.Add(segment);
        }

        return string.Join('/', parts);
    }
}
