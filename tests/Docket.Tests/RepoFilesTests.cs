using System.Diagnostics;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The shell's reads from git, against a throwaway repository.</summary>
public sealed class RepoFilesTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "docket-repofiles-" + Guid.NewGuid().ToString("N"));

    public RepoFilesTests()
    {
        Directory.CreateDirectory(_repo);
        Git("init", "-q");
        Git("config", "user.email", "test@example.com");
        Git("config", "user.name", "test");
        Git("config", "core.autocrlf", "false");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_repo, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_repo, recursive: true);
    }

    [Fact]
    public void A_written_path_through_a_link_is_refused()
    {
        var outside = Path.Combine(Path.GetTempPath(), "docket-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            Directory.CreateDirectory(Path.Combine(_repo, "docs"));
            LinkDirectory(Path.Combine(_repo, "docs", "out"), outside);

            RepoFiles.WritablePath(_repo, "docs/reviewed.txt").Should().Be(Path.Combine(_repo, "docs", "reviewed.txt"));
            var through = () => RepoFiles.WritablePath(_repo, "docs/out/reviewed.txt");
            through.Should().Throw<IOException>().WithMessage("*link*");

            // The same link with its target gone still points outside.
            Directory.Delete(outside);
            var dangling = () => RepoFiles.WritablePath(_repo, "docs/out/reviewed.txt");
            dangling.Should().Throw<IOException>().WithMessage("*link*");
            var atLink = () => RepoFiles.WritablePath(_repo, "docs/out");
            atLink.Should().Throw<IOException>().WithMessage("*link*");
        }
        finally
        {
            // A junction is removed as a directory; a dangling symbolic link on Unix only as a file.
            var link = Path.Combine(_repo, "docs", "out");
            if (OperatingSystem.IsWindows())
                Directory.Delete(link);
            else
                File.Delete(link);
            if (Directory.Exists(outside))
                Directory.Delete(outside);
        }
    }

    // A junction on Windows, which needs no privilege; a symbolic link elsewhere.
    private static void LinkDirectory(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var p = Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true })!;
        p.WaitForExit();
        p.ExitCode.Should().Be(0);
    }

    [Fact]
    public void A_non_ascii_path_is_listed_and_read_at_a_revision()
    {
        Write("docs/café.md", "# Café\n");
        Commit();

        RepoFiles.List(_repo).Should().Contain("docs/café.md");
        var (files, read) = RepoFiles.AtRevision(_repo, "HEAD", DocketRun.IsMarkdown);
        files.Should().Contain("docs/café.md");
        read("docs/café.md").Should().Be("# Café\n");
    }

    [Fact]
    public void A_gitlink_named_like_markdown_is_not_read()
    {
        Write("a.md", "# A\n");
        Commit();
        var sha = Git("rev-parse", "HEAD").Trim();
        Git("update-index", "--add", "--cacheinfo", $"160000,{sha},vendor.md");
        Git("commit", "-q", "-m", "gitlink");

        var (files, read) = RepoFiles.AtRevision(_repo, "HEAD", DocketRun.IsMarkdown);
        files.Should().Equal("a.md");
        read("a.md").Should().Be("# A\n");
    }

    [Fact]
    public void A_subdirectory_repo_reads_the_revision_relative_to_itself()
    {
        Write("outside.md", "# Out\n");
        Write("docs/adr/x.md", "# X\n");
        Commit();

        var docs = Path.Combine(_repo, "docs");
        RepoFiles.List(docs).Should().Equal("adr/x.md");
        var (files, read) = RepoFiles.AtRevision(docs, "HEAD", DocketRun.IsMarkdown);
        files.Should().Equal("adr/x.md");
        read("adr/x.md").Should().Be("# X\n");
    }

    // A deadlock can only show as a hang, so this one test has a timeout. It bounds the failure; a pass does not wait on it.
    [Fact(Timeout = 120_000)]
    public async Task A_git_command_that_fills_stderr_does_not_hang()
    {
        // An alias runs a shell command through git: a megabyte on stderr, far more than a pipe buffer, and no stdout.
        var run = Task.Run(() => RepoFiles.Run(_repo, ["-c", "alias.spew=!yes x | head -c 1000000 >&2", "spew"]));
        (await run).Should().BeEmpty();
    }

    [Fact]
    public void A_bom_reads_the_same_from_the_working_tree_and_a_revision()
    {
        var text = "﻿---\nid: bom\ntype: adr\n---\n# Bom\n";
        Write("bom.md", text);
        Commit();

        var (_, read) = RepoFiles.AtRevision(_repo, "HEAD", DocketRun.IsMarkdown);
        var fromGit = DocParser.Parse(new SourceDoc("bom.md", read("bom.md")));
        var fromDisk = DocParser.Parse(new SourceDoc("bom.md", File.ReadAllText(Path.Combine(_repo, "bom.md"))));

        fromGit.Frontmatter!.Id.Should().Be("bom");
        fromDisk.Frontmatter!.Id.Should().Be("bom");
    }

    [Fact]
    public void A_wanted_source_file_is_read_at_a_revision()
    {
        Write("a.md", "# A\n");
        Write("src/a.cs", "// [[a]]\n");
        Commit();

        var (_, read) = RepoFiles.AtRevision(_repo, "HEAD", p => p is "a.md" or "src/a.cs");
        read("src/a.cs").Should().Be("// [[a]]\n");
    }

    private void Write(string path, string text)
    {
        var full = Path.Combine(_repo, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private void Commit()
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", "test");
    }

    private string Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git", ["-C", _repo, .. args])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output;
    }
}
