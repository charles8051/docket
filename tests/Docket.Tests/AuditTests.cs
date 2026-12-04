using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The pure half of `docket audit`: pairs, decision text, code window, and reading the model's reply.</summary>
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

    [Theory]
    [InlineData("""{"verdict":"drifted","confidence":0.9,"explanation":"Retries twice."}""", Audit.Agreement.Drifted, 0.9)]
    [InlineData("```json\n{\"verdict\": \"Agrees\", \"confidence\": 1.4, \"explanation\": \"ok\"}\n```", Audit.Agreement.Agrees, 1.0)]
    [InlineData("""{"verdict":"maybe"}""", Audit.Agreement.Unsure, 0.0)]
    [InlineData("""{"verdict":1,"confidence":"high","explanation":[]}""", Audit.Agreement.Unsure, 0.0)]
    [InlineData("""[{"verdict":"drifted","confidence":0.5}]""", Audit.Agreement.Drifted, 0.5)]
    public void Reads_the_reply(string reply, Audit.Agreement agreement, double confidence)
    {
        var v = Audit.ParseVerdict(reply);
        v.Agreement.Should().Be(agreement);
        v.Confidence.Should().Be(confidence);
    }

    [Fact]
    public void An_unreadable_reply_is_unsure_and_keeps_the_text()
    {
        var v = Audit.ParseVerdict("I think it is fine");
        v.Agreement.Should().Be(Audit.Agreement.Unsure);
        v.Explanation.Should().Contain("I think it is fine");
    }

    [Fact]
    public void Any_reply_parses_without_throwing() =>
        Gen.String.Sample(s => Audit.ParseVerdict(s) is { Confidence: >= 0 and <= 1 });

    [Fact]
    public void Renders_one_line_and_the_explanation()
    {
        var pair = Pairs()[0];
        Audit.Render(pair, new Audit.Verdict(Audit.Agreement.Drifted, 0.85, "Retries twice."))
            .Should().Be("src/pay.cs:3: DRIFTED (0.85) pay-adr/D1 \"Decision 1: Retry three times\"\n    Retries twice.");
    }

    private static CitationFit.Fit MisfitOfD1()
    {
        var c1 = new CitationFit.Candidate(new DecisionNode("pay-adr/D1", "pay-adr", 1, null, "Decision 1: Retry"), "docs/pay.md", "## Decision 1: Retry\nRetry three times.");
        var c3 = new CitationFit.Candidate(new DecisionNode("pay-adr/D3", "pay-adr", 3, null, "Decision 3: Jitter"), "docs/pay.md", "## Decision 3: Jitter\nAdd jitter.");
        return new CitationFit.Fit(new Citation("src/pay.cs", 3, "pay-adr/D1"), c1, 0.6, 2, 2, c3, 0.8, 2, c3, 0.8);
    }

    [Fact]
    public void The_citation_question_shows_the_code_and_both_decisions()
    {
        var prompt = Audit.CitationUserPrompt(MisfitOfD1(), ">> 3: Jitter();");
        prompt.Should().Contain(">> 3: Jitter();").And.Contain("Retry three times.").And.Contain("Add jitter.");
        prompt.IndexOf("Retry three times.", StringComparison.Ordinal).Should().BeLessThan(prompt.IndexOf("Add jitter.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"follows":"other","confidence":0.8,"explanation":"Jitter."}""", Audit.Follows.Other, 0.8)]
    [InlineData("```json\n{\"follows\":\"Cited\",\"confidence\":2}\n```", Audit.Follows.Cited, 1.0)]
    [InlineData("""{"follows":"both"}""", Audit.Follows.Both, 0.0)]
    [InlineData("""{"follows":"neither","confidence":0.4}""", Audit.Follows.Neither, 0.4)]
    [InlineData("""{"follows":3}""", Audit.Follows.Unsure, 0.0)]
    [InlineData("no idea", Audit.Follows.Unsure, 0.0)]
    public void Reads_the_citation_reply(string reply, Audit.Follows follows, double confidence)
    {
        var v = Audit.ParseCitationVerdict(reply);
        v.Follows.Should().Be(follows);
        v.Confidence.Should().Be(confidence);
    }

    [Fact]
    public void Any_citation_reply_parses_without_throwing() =>
        Gen.String.Sample(s => Audit.ParseCitationVerdict(s) is { Confidence: >= 0 and <= 1 });

    [Fact]
    public void A_wrong_citation_names_the_decision_the_code_follows() =>
        Audit.RenderCitation(MisfitOfD1(), new Audit.CitationVerdict(Audit.Follows.Other, 0.9, "It adds jitter."))
            .Should().Be("src/pay.cs:3: CITE (0.90) pay-adr/D1 -> pay-adr/D3 \"Decision 3: Jitter\"\n    It adds jitter.");
}
