using System.Diagnostics;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>
/// The shell end to end: the built `docket` run as a process against a throwaway repository. These check the wiring
/// the core cannot see: argument parsing, which files each verb reads, output streams and exit codes. Each run waits
/// for the process to exit, so nothing here depends on timing.
/// </summary>
public sealed class CliTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "docket-cli-" + Guid.NewGuid().ToString("N"));

    private const string Adr = "---\nid: pay-adr\ntype: adr\nstatus: accepted\n---\n# Pay\n\n## Decision 1: Retry\n\n## Decision 2: Timeout\n";

    public CliTests()
    {
        Directory.CreateDirectory(_repo);
        Git("init", "-q");
        Git("config", "user.email", "test@example.com");
        Git("config", "user.name", "test");
        Git("config", "core.autocrlf", "false");
        Write(".docket.json", """{ "citations": ["src/"] }""");
        Write("docs/pay.md", Adr);
        Write("src/Pay.cs", "// [[pay-adr/D1]]\nretry();\n");
        Commit();
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_repo, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_repo, recursive: true);
    }

    [Fact]
    public void No_verb_prints_the_usage_and_exits_2()
    {
        var run = Docket();
        run.Exit.Should().Be(2);
        run.Err.Should().Contain("docket check");
    }

    [Theory]
    [InlineData("check", "--write")]
    [InlineData("why", "--since", "HEAD")]
    [InlineData("frobnicate")]
    public void An_argument_the_verb_does_not_take_exits_2(params string[] args) => Docket(args).Exit.Should().Be(2);

    [Fact]
    public void A_clean_repository_checks_with_exit_0()
    {
        var run = Docket("check");
        run.Exit.Should().Be(0);
        run.Out.Should().Contain("1 docs, 2 decisions").And.Contain("1 citations: 0 errors");
    }

    [Fact]
    public void A_broken_reference_fails_with_exit_1_and_an_annotation_under_actions()
    {
        Write("docs/pay.md", Adr + "\nSee [[nowhere]].\n");

        var local = Docket("check");
        local.Exit.Should().Be(1);
        local.Out.Should().Contain("docs/pay.md:12: error DK010").And.NotContain("::error");

        Docket(["check"], actions: true).Out.Should().Contain("::error file=docs/pay.md,line=12,title=DK010::");
    }

    [Fact]
    public void A_baseline_records_errors_so_the_check_passes_until_a_new_one()
    {
        Write(".docket.json", """{ "citations": ["src/"], "baseline": ".docket-baseline.txt" }""");
        Write("docs/pay.md", Adr + "\nSee [[nowhere]].\n");

        Docket("baseline").Exit.Should().Be(0);
        File.ReadAllText(Path.Combine(_repo, ".docket-baseline.txt")).Should().Contain("DK010::docs/pay.md::nowhere");
        Docket("check").Exit.Should().Be(0);

        Write("docs/pay.md", Adr + "\nSee [[nowhere]] and [[elsewhere]].\n");
        var run = Docket("check");
        run.Exit.Should().Be(1);
        run.Out.Should().Contain("NEW   DK010::docs/pay.md::elsewhere").And.Contain("1 new, 1 known");
    }

    [Fact]
    public void Since_fails_on_a_deleted_decision_and_exits_2_on_a_bad_revision()
    {
        Write("docs/pay.md", Adr.Replace("\n## Decision 2: Timeout\n", "", StringComparison.Ordinal));

        var run = Docket("check", "--since", "HEAD");
        run.Exit.Should().Be(1);
        run.Out.Should().Contain("DK040");

        Docket("check", "--since", "no-such-rev").Exit.Should().Be(2);
    }

    [Fact]
    public void A_graph_path_that_cannot_be_written_exits_2_with_the_reason()
    {
        var run = Docket("check", "--graph", "no/such/dir/g.json");
        run.Exit.Should().Be(2);
        run.Err.Should().StartWith("docket: ");
    }

    [Fact]
    public void The_graph_lists_each_decision_with_its_citations()
    {
        Docket("check", "--graph", "g.json").Exit.Should().Be(0);
        var json = File.ReadAllText(Path.Combine(_repo, "g.json"));
        json.Should().Contain("\"citedBy\"").And.Contain("\"path\": \"src/Pay.cs\"");
    }

    [Fact]
    public void Migrate_prints_its_plan_and_writes_only_when_asked()
    {
        Write("docs/notes.md", "# Notes\n");

        var plan = Docket("migrate");
        plan.Exit.Should().Be(0);
        plan.Out.Should().Contain("docs/notes.md: id: notes");
        File.ReadAllText(Path.Combine(_repo, "docs/notes.md")).Should().Be("# Notes\n");

        Docket("migrate", "--write").Exit.Should().Be(0);
        File.ReadAllText(Path.Combine(_repo, "docs/notes.md")).Should().StartWith("---\nid: notes\n");
    }

    [Fact]
    public void Why_explains_the_named_files_and_exits_2_on_a_typo_or_a_path_outside()
    {
        var run = Docket("why", "src");
        run.Exit.Should().Be(0);
        run.Out.Should().Contain("src/Pay.cs:1: pay-adr/D1 \"Decision 1: Retry\" (docs/pay.md, accepted)");

        var typo = Docket("why", "src", "scr");
        typo.Exit.Should().Be(2);
        typo.Err.Should().Contain("no source file at scr");

        Docket("why", "..").Exit.Should().Be(2);
        Docket("why").Exit.Should().Be(2);
    }

    [Fact]
    public void Why_body_prints_the_text_of_each_cited_decision_and_only_why_takes_it()
    {
        Write("docs/pay.md", Adr + "\nRetry twice, then give up.\n");
        Write("src/Pay.cs", "// [[pay-adr/D2]]\n");

        var run = Docket("why", "--body", "src/Pay.cs");
        run.Exit.Should().Be(0);
        run.Out.Should().Contain("    pay-adr/D2:\n        Retry twice, then give up.");

        Docket("check", "--body").Exit.Should().Be(2);
    }

    [Fact]
    public void Delta_needs_since_prints_nothing_without_changes_and_a_report_with_them()
    {
        Docket("delta").Exit.Should().Be(2);

        var quiet = Docket("delta", "--since", "HEAD");
        quiet.Exit.Should().Be(0);
        quiet.Out.Should().BeEmpty();
        quiet.Err.Should().Contain("no decision changes");

        Write("docs/pay.md", Adr + "\n## Decision 3: Backoff\n");
        Write("src/Pay.cs", "// [[pay-adr/D1]]\nretry(); // [[pay-adr/D3]]\n");
        var run = Docket("delta", "--since", "HEAD");
        run.Exit.Should().Be(0);
        run.Out.Should().StartWith("<!-- docket:delta -->")
            .And.Contain("### Added\n\n- `pay-adr/D3`")
            .And.Contain("- `src/Pay.cs:2` cites `pay-adr/D3`");
    }

    [Fact]
    public void Uncited_lists_decisions_no_code_cites_and_exits_2_without_citations()
    {
        var run = Docket("uncited", "--status", "Accepted");
        run.Exit.Should().Be(0);
        run.Out.Should().Contain("docs/pay.md: pay-adr/D2 \"Decision 2: Timeout\" (accepted)")
            .And.Contain("1 of 2 live decisions in docs with status Accepted have no citation");

        Write(".docket.json", "{}");
        Docket("uncited").Exit.Should().Be(2);
    }

    private sealed record Result(int Exit, string Out, string Err);

    private Result Docket(params string[] args) => Docket(args, actions: false);

    private Result Docket(string[] args, bool actions)
    {
        var dll = typeof(RepoFiles).Assembly.Location;
        var psi = new ProcessStartInfo("dotnet", [dll, .. args])
        {
            WorkingDirectory = _repo,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };

        // CI sets these; the tests decide them.
        psi.Environment["GITHUB_ACTIONS"] = actions ? "true" : null;
        psi.Environment["GITHUB_WORKSPACE"] = actions ? _repo : null;

        using var process = Process.Start(psi)!;
        var err = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return new Result(process.ExitCode, output.Replace("\r\n", "\n", StringComparison.Ordinal), err.Result.Replace("\r\n", "\n", StringComparison.Ordinal));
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

    private void Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git", ["-C", _repo, .. args]) { RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(psi)!;
        var err = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)}: {err.Result}");
    }
}
