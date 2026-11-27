using System.Diagnostics;
using DocGraph.Core;

namespace DocGraph;

/// <summary>Shell: the repo's files as git sees them (tracked, plus untracked files that are not ignored).</summary>
public static class RepoFiles
{
    /// <exception cref="InvalidOperationException">git failed or is not a repository.</exception>
    public static IReadOnlyList<string> List(string repo)
    {
        var psi = new ProcessStartInfo("git", ["-C", repo, "ls-files", "-z", "--cached", "--others", "--exclude-standard"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("git did not start");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(error.Trim());

        // --cached still lists a tracked file deleted in the working tree; it is not there to read or link to.
        return output
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .Where(path => File.Exists(Path.Combine(repo, path)))
            .ToList();
    }

    /// <summary>The repo's <c>.docgraph.json</c>, or the empty config when there is none.</summary>
    /// <exception cref="FormatException">The file exists and is malformed.</exception>
    public static DocGraphConfig LoadConfig(string repo)
    {
        var path = Path.Combine(repo, DocGraphConfig.FileName);
        return File.Exists(path) ? DocGraphConfig.Parse(File.ReadAllText(path)) : DocGraphConfig.Empty;
    }
}
