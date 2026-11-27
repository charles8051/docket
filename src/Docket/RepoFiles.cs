using System.Diagnostics;
using Docket.Core;

namespace Docket;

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

    /// <summary>The markdown files at <paramref name="revision"/> and their text, read from git, not the working tree.</summary>
    /// <exception cref="InvalidOperationException">git failed, or <paramref name="revision"/> does not name a commit.</exception>
    public static (IReadOnlyList<string> Files, Func<string, string> Read) AtRevision(string repo, string revision)
    {
        var files = Run(repo, ["ls-tree", "-r", "-z", "--name-only", revision])
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        // One `git cat-file --batch` for every markdown file, rather than one `git show` process each.
        var markdown = files.Where(DocketRun.IsMarkdown).ToList();
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var psi = new ProcessStartInfo("git", ["-C", repo, "cat-file", "--batch"])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using (var process = Process.Start(psi) ?? throw new InvalidOperationException("git did not start"))
        {
            var input = process.StandardInput;
            input.NewLine = "\n";
            var writer = Task.Run(() =>
            {
                foreach (var path in markdown)
                    input.WriteLine($"{revision}:{path}");
                input.Close();
            });

            var output = process.StandardOutput.BaseStream;
            foreach (var path in markdown)
            {
                var header = ReadLine(output);
                var parts = header.Split(' ');
                if (parts.Length != 3 || parts[1] != "blob")
                    throw new InvalidOperationException($"git cat-file could not read {revision}:{path}: {header}");
                var body = new byte[long.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture)];
                output.ReadExactly(body);
                output.ReadByte(); // the newline after each object
                texts[path] = System.Text.Encoding.UTF8.GetString(body);
            }

            writer.Wait();
            process.WaitForExit();
        }

        return (files, path => texts[path]);
    }

    private static string ReadLine(Stream stream)
    {
        var bytes = new List<byte>();
        int b;
        while ((b = stream.ReadByte()) is not -1 and not '\n')
            bytes.Add((byte)b);
        return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string Run(string repo, string[] args)
    {
        var psi = new ProcessStartInfo("git", ["-C", repo, .. args]) { RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("git did not start");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)}: {error.Trim()}");
        return output;
    }

    /// <summary>The repo's <c>.docket.json</c>, or the empty config when there is none.</summary>
    /// <exception cref="FormatException">The file exists and is malformed.</exception>
    public static DocketConfig LoadConfig(string repo)
    {
        var path = Path.Combine(repo, DocketConfig.FileName);
        return File.Exists(path) ? DocketConfig.Parse(File.ReadAllText(path)) : DocketConfig.Empty;
    }
}
