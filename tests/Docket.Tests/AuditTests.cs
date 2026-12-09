using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>What a reader of `docket audit` is shown: pairs, decision text and the code window.</summary>
public sealed class AuditTests
{
    private const string Adr = """
        ---
        id: pay-adr
        type: adr
        status: accepted
        ---
        # Payments

        ## Decision 1: Retry three times
        Retry a failed charge three times.

        ```text
        # not a heading
        ```

        ### Detail
        With a one second pause.

        ## Decision 2: Old
        Superseded-by: [[pay-adr/D3]]

        ## Decision 3: Jitter
        Add jitter.

        ## Notes
        Not part of any decision.
        """;

    private const string Code = "line 1\nline 2\n// [[pay-adr/D1]]\nRetry(3);\n// [[pay-adr/D2]]\n// [[pay-adr]]\n// [[pay-adr/D3]]\n";

    private static IReadOnlyList<Audit.Pair> Pairs()
    {
        var files = new Dictionary<string, string> { ["docs/pay.md"] = Adr, ["src/pay.cs"] = Code };
        var graph = DocketRun.Check(files.Keys.ToList(), p => files[p], new CheckOptions(Citations: ["src/"]));
        return Audit.Pairs(graph, graph.Citations, p => files[p]);
    }

    [Fact]
    public void Only_live_decisions_are_paired() =>
        Pairs().Select(p => p.Decision.Id).Should().Equal("pay-adr/D1", "pay-adr/D3");

    [Fact]
    public void Decision_text_runs_through_subheadings_and_fences_to_the_next_decision()
    {
        var text = Pairs()[0].DecisionText;
        text.Should().StartWith("## Decision 1: Retry three times");
        text.Should().Contain("# not a heading").And.Contain("With a one second pause.");
        text.Should().NotContain("Decision 2");
    }

    [Fact]
    public void Decision_text_stops_at_a_heading_of_the_same_level() =>
        Pairs()[1].DecisionText.Should().Be("## Decision 3: Jitter\nAdd jitter.");

    [Fact]
    public void A_shorter_fence_inside_a_longer_one_does_not_close_it()
    {
        var lines = new[] { "## Decision 1: A", "````md", "```", "## Not a heading", "```", "````", "Tail.", "## Decision 2: B" };
        Audit.DecisionText(lines, 1).Should().Contain("## Not a heading").And.EndWith("Tail.");
    }

    [Fact]
    public void Code_window_numbers_lines_and_marks_the_citation() =>
        Pairs()[0].Code.Split('\n').Should().Contain(">> 3: // [[pay-adr/D1]]").And.Contain("   4: Retry(3);");

    [Fact]
    public void Code_window_stays_inside_the_file() =>
        Gen.Int[1, 60].Select(Gen.Int[1, 200]).Sample((count, line) =>
        {
            var lines = Enumerable.Range(1, count).Select(i => $"l{i}").ToList();
            var cited = Math.Min(line, count);
            var window = Audit.CodeWindow(lines, cited).Split('\n');
            return window.Length <= Audit.Before + Audit.After + 1
                && window.Count(w => w.StartsWith(">>", StringComparison.Ordinal)) == 1
                && window.All(w => w.EndsWith(": l" + w.Split(':')[0].TrimStart('>', ' '), StringComparison.Ordinal));
        });
}
