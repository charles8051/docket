using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;

namespace Docket.Tests;

/// <summary><c>docket audit</c> end to end, against a throwaway repository. No model is involved.</summary>
public sealed class WorklistCliTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "docket-worklist-" + Guid.NewGuid().ToString("N"));

    private const string Adr = "---\nid: pay-adr\ntype: adr\nstatus: accepted\n---\n# Pay\n\n## Decision 1: Retry\n\nRetry three times.\n\n## Decision 2: Timeout\n\nGive up after a minute.\n";

    private const string Pay = "// [[pay-adr/D1]]\nretry(3);\n";

    private const string Wait = "// [[pay-adr/D2]]\nwait(60);\n";

    public WorklistCliTests()
    {
        Directory.CreateDirectory(_repo);
        Git("init", "-q", "-b", "main");
        Git("config", "user.email", "test@example.com");
        Git("config", "user.name", "test");
        Git("config", "core.autocrlf", "false");
        Write(".docket.json", """{ "citations": ["src/"], "reviewed": ".docket-reviewed.txt" }""");
        Write("docs/pay.md", Adr);
        Write("src/Pay.cs", Pay);
        Write("src/Wait.cs", Wait);
        Commit();
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_repo, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_repo, recursive: true);
    }

    [Fact]
    public void Everything_is_listed_until_it_is_reviewed()
    {
        var first = Docket("audit");
        first.Exit.Should().Be(0, first.Err);
        first.Out.Should().StartWith("How to work this list:")
            .And.Contain("src/Pay.cs:1  new")
            .And.Contain("record with: docket audit --review <target> --verdict complies|violates|unsure")
            .And.Contain("worklist: 2 listed, 0 known, 0 reviewed, 0 stale");

        Docket("audit", "--review", "all", "--by", "agent").Exit.Should().Be(0);

        Docket("audit").Out.Should().Contain("worklist: 0 listed, 0 known, 2 reviewed, 0 stale");
    }

    [Fact]
    public void A_changed_line_relists_only_its_citation_with_the_history()
    {
        Docket("audit", "--review", "all", "--by", "agent", "--note", "Counts match.").Exit.Should().Be(0);
        Commit();
        Write("src/Pay.cs", Pay.Replace("retry(3)", "retry(5)"));

        var run = Docket("audit");

        run.Out.Should().Contain("src/Pay.cs:1  code changed")
            .And.Contain("previous: complies by agent at ")
            .And.Contain("Counts match.")
            .And.Contain("-retry(3);")
            .And.Contain("+retry(5);")
            .And.Contain("worklist: 1 listed, 0 known, 1 reviewed, 1 stale")
            .And.NotContain("src/Wait.cs:1  ");
    }

    [Fact]
    public void A_changed_decision_relists_its_citations_with_its_diff()
    {
        Docket("audit", "--review", "all").Exit.Should().Be(0);
        Write("docs/pay.md", Adr.Replace("three times", "five times"));

        var run = Docket("audit");

        run.Out.Should().Contain("src/Pay.cs:1  decision changed")
            .And.Contain("+Retry five times.")
            .And.Contain("worklist: 1 listed");
    }

    [Fact]
    public void A_violation_is_known_until_its_code_changes()
    {
        Docket("audit", "--review", "src/Pay.cs:1", "--verdict", "violates", "--by", "agent", "--note", "Retries once.")
            .Exit.Should().Be(0);

        var run = Docket("audit");
        run.Out.Should().Contain("known (already judged)")
            .And.Contain("pay-adr/D1  src/Pay.cs:1  violates by agent at ")
            .And.Contain("Retries once.")
            .And.Contain("worklist: 1 listed, 1 known, 0 reviewed, 0 stale");

        Write("src/Pay.cs", Pay.Replace("retry(3)", "retry(4)"));
        Docket("audit").Out.Should().Contain("src/Pay.cs:1  code changed").And.Contain("worklist: 2 listed, 0 known");
    }

    [Fact]
    public void Review_is_refused_on_a_dirty_tree_and_the_reviewed_file_does_not_count()
    {
        Write("src/Pay.cs", Pay + "more();\n");

        var run = Docket("audit", "--review", "all");

        run.Exit.Should().Be(2);
        run.Err.Should().Contain("uncommitted changes");
        File.Exists(Path.Combine(_repo, ".docket-reviewed.txt")).Should().BeFalse();

        Commit();
        Docket("audit", "--review", "src/Pay.cs:1").Exit.Should().Be(0);
        Docket("audit", "--review", "src/Wait.cs:1").Exit.Should().Be(0);
    }

    [Fact]
    public void An_unreachable_rev_shows_the_whole_window_and_section()
    {
        Docket("audit", "--review", "all", "--note", "Fine.").Exit.Should().Be(0);
        var file = Path.Combine(_repo, ".docket-reviewed.txt");
        File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "rev=[0-9a-f]+", "rev=" + new string('1', 40)));
        Write("src/Pay.cs", Pay.Replace("retry(3)", "retry(5)"));

        var run = Docket("audit");

        run.Out.Should().Contain("(rev is unreachable)")
            .And.Contain("Fine.")
            .And.Contain("retry(5);")
            .And.Contain("Retry three times.")
            .And.NotContain("code diff since");
    }

    [Fact]
    public void Since_narrows_the_list_and_shows_the_hunks()
    {
        Write("src/Pay.cs", Pay.Replace("retry(3)", "retry(5)"));
        Commit();

        var run = Docket("audit", "--since", "HEAD~1");

        run.Exit.Should().Be(0, run.Err);
        run.Out.Should().Contain("code diff since HEAD~1").And.Contain("+retry(5);").And.Contain("worklist: 1 listed");
    }

    [Fact]
    public void Json_opens_with_the_instructions_and_gives_each_row_its_target()
    {
        var run = Docket("audit", "--format", "json");

        var lines = run.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        lines.Should().HaveCount(4);
        lines[0].GetProperty("instructions").GetString().Should().StartWith("How to work this list:");
        lines[1].GetProperty("why").GetString().Should().Be("new");
        lines[0].GetProperty("review").GetString().Should().Contain("--review <target>");
        lines[1].GetProperty("target").GetString().Should().Be("src/Pay.cs:1");
        lines[3].GetProperty("summary").GetProperty("listed").GetInt32().Should().Be(2);
    }

    [Fact]
    public void Branches_that_review_different_sites_merge_cleanly()
    {
        // Three sites, so the two the branches review are not adjacent.
        Write("src/Retry.cs", Pay);
        Commit();
        Docket("audit", "--review", "all").Exit.Should().Be(0);
        Commit();
        Git("branch", "other");

        Review("src/Pay.cs:1");
        Git("checkout", "-q", "other");
        Review("src/Wait.cs:1");
        Git("merge", "-q", "--no-edit", "main");

        Docket("audit").Out.Should().Contain("2 known, 1 reviewed, 0 stale");

        void Review(string target)
        {
            Docket("audit", "--review", target, "--verdict", "unsure").Exit.Should().Be(0);
            Commit();
        }
    }

    [Fact]
    public void A_target_with_a_space_is_quoted_in_text_and_raw_in_json()
    {
        Write("src/Re try.cs", Pay);
        Commit();

        Docket("audit").Out.Should().Contain("'src/Re try.cs:1'  new");
        var row = Docket("audit", "--format", "json", "src/Re try.cs").Out.Split('\n')[1];
        var target = JsonDocument.Parse(row).RootElement.GetProperty("target").GetString()!;

        target.Should().Be("src/Re try.cs:1");
        Docket("audit", "--review", target).Exit.Should().Be(0);
    }

    [Fact]
    public void A_limit_cuts_the_list_and_review_all_records_only_what_was_shown()
    {
        var run = Docket("audit", "--limit", "1");
        run.Out.Should().Contain("src/Pay.cs:1  new").And.NotContain("src/Wait.cs:1  ")
            .And.Contain("worklist: 2 listed").And.Contain("showing 1; 1 more");

        Docket("audit", "--limit", "1", "--review", "all").Err.Should().Contain("1 review(s) recorded as complies; 1 still listed");

        Docket("audit").Out.Should().Contain("src/Wait.cs:1  new").And.Contain("worklist: 1 listed").And.NotContain("showing ");
    }

    [Fact]
    public void A_decision_narrows_the_list_and_an_unknown_one_exits_2()
    {
        Docket("audit", "--decision", "pay-adr/D2").Out.Should().Contain("src/Wait.cs:1  new").And.Contain("worklist: 1 listed");
        Docket("audit", "--decision", "pay-adr/D9").Exit.Should().Be(2);
    }

    [Fact]
    public void Pruning_one_decision_leaves_the_entries_of_others()
    {
        Docket("audit", "--review", "all").Exit.Should().Be(0);
        Write("src/Pay.cs", Pay.Replace("retry(3)", "retry(5)"));
        Write("src/Wait.cs", Wait.Replace("wait(60)", "wait(90)"));

        Docket("audit", "--decision", "pay-adr/D2", "--prune").Out.Should().Contain("1 stale");

        Docket("audit").Out.Should().Contain("src/Pay.cs:1  code changed").And.Contain("src/Wait.cs:1  new");
    }

    [Fact]
    public void Entries_from_the_removed_checks_are_skipped_and_dropped_on_prune()
    {
        const string old = "# A cite review.\ncite::src/Pay.cs::pay-adr/D1::pay-adr/D2 code=000000000001 decision=000000000002 other=000000000003 by=x\n";
        Write(".docket-reviewed.txt", old);

        var run = Docket("audit");
        run.Exit.Should().Be(0, run.Err);
        run.Err.Should().Contain("1 line(s) from the removed cite and drift checks");
        run.Out.Should().Contain("worklist: 2 listed, 0 known, 0 reviewed, 0 stale");

        Docket("audit", "--prune").Exit.Should().Be(0);
        File.ReadAllText(Path.Combine(_repo, ".docket-reviewed.txt")).Should().NotContain("cite::").And.NotContain("A cite review.");
    }

    private (int Exit, string Out, string Err) Docket(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet", [typeof(RepoFiles).Assembly.Location, .. args])
        {
            WorkingDirectory = _repo,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        using var process = Process.Start(psi)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Replace("\r\n", "\n"), error.Result);
    }

    private void Write(string path, string text)
    {
        var full = Path.Combine(_repo, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private void Commit()
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", "test");
    }

    private void Git(params string[] args) => RepoFiles.Run(_repo, args);
}
