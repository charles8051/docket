using System.Diagnostics;
using Docket.Core;

namespace Docket;

/// <summary>Shell: the repo's files as git sees them (tracked, plus untracked files that are not ignored).</summary>
public static class RepoFiles
{
    /// <exception cref="InvalidOperationException">git failed or is not a repository.</exception>
    public static IReadOnlyList<string> List(string repo)
    {
        var output = Run(repo, ["ls-files", "-z", "--cached", "--others", "--exclude-standard"]);

        // --cached still lists a tracked file deleted in the working tree; it is not there to read or link to.
        return output
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .Where(path => File.Exists(Path.Combine(repo, path)))
            .ToList();
    }

    /// <summary>
    /// The files at <paramref name="revision"/>, and the text of each one <paramref name="wanted"/> accepts, read from
    /// git, not the working tree.
    /// </summary>
    /// <exception cref="InvalidOperationException">git failed, or <paramref name="revision"/> does not name a commit.</exception>
    public static (IReadOnlyList<string> Files, Func<string, string> Read) AtRevision(string repo, string revision, Func<string, bool> wanted)
    {
        // Paths are relative to the repo directory, as List returns them, but `rev:path` resolves from the
        // repository root. With --repo pointing at a subdirectory the two differ by this prefix.
        var prefix = Run(repo, ["rev-parse", "--show-prefix"]).TrimEnd('\n');

        // --full-tree lists from the root whatever the directory. Only blobs have text: a gitlink is a commit.
        var files = Run(repo, ["ls-tree", "-r", "-z", "--full-tree", revision])
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Split('\t', 2))
            .Where(entry => entry[0].Split(' ')[1] == "blob" && entry[1].StartsWith(prefix, StringComparison.Ordinal))
            .Select(entry => entry[1][prefix.Length..])
            .ToList();

        // One `git cat-file --batch` for every wanted file, rather than one `git show` process each.
        var markdown = files.Where(wanted).ToList();
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var psi = Git(repo, ["cat-file", "--batch"]);
        psi.RedirectStandardInput = true;
        psi.StandardInputEncoding = Utf8;
        using (var process = Process.Start(psi) ?? throw new InvalidOperationException("git did not start"))
        {
            // Nothing else reads stderr, and a full stderr pipe would stop git mid-batch.
            var errors = process.StandardError.ReadToEndAsync();
            var input = process.StandardInput;
            input.NewLine = "\n";
            var writer = Task.Run(() =>
            {
                foreach (var path in markdown)
                    input.WriteLine($"{revision}:{prefix}{path}");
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
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"git cat-file --batch: {errors.Result.Trim()}");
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

    // git writes paths as UTF-8 bytes, and the default is the console code page, which on Windows garbles a
    // non-ASCII path. No BOM, or the first line written to stdin would carry one.
    private static readonly System.Text.UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private static ProcessStartInfo Git(string repo, string[] args) => new("git", ["-C", repo, .. args])
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Utf8,
        StandardErrorEncoding = Utf8,
    };

    internal static string Run(string repo, string[] args)
    {
        using var process = Process.Start(Git(repo, args)) ?? throw new InvalidOperationException("git did not start");
        // Drain both pipes at once. Reading stdout to the end first deadlocks when git fills the stderr pipe meanwhile.
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)}: {error.Result.Trim()}");
        return output;
    }

    /// <summary>
    /// <paramref name="relative"/> joined to <paramref name="repo"/>, for a file docket writes. A symbolic link at the
    /// path or at any directory between it and the repository root could send the write elsewhere, so it is refused.
    /// </summary>
    /// <exception cref="IOException">A part of the path below the repository root is a link.</exception>
    public static string WritablePath(string repo, string relative)
    {
        var current = repo;
        foreach (var segment in relative.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
                continue;
            current = Path.Combine(current, segment);
            // A dangling link does not exist, but it still redirects a write, so ask about the link itself.
            if (new FileInfo(current).LinkTarget is not null || new DirectoryInfo(current).LinkTarget is not null)
                throw new IOException($"{relative}: {Path.GetRelativePath(repo, current)} is a link; docket writes only inside the repository");
        }

        return current;
    }

    /// <summary>The repo's <c>.docket.json</c>, or the empty config when there is none.</summary>
    /// <exception cref="FormatException">The file exists and is malformed.</exception>
    public static DocketConfig LoadConfig(string repo)
    {
        var path = Path.Combine(repo, DocketConfig.FileName);
        return File.Exists(path) ? DocketConfig.Parse(File.ReadAllText(path)) : DocketConfig.Empty;
    }
}
