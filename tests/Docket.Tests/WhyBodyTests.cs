using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The text of a decision, and `docket why --body`, which prints it. Pure.</summary>
public sealed class WhyBodyTests
{
    private const string Adr = """
        ---
        id: pay-adr
        type: adr
        status: accepted
        ---
        # Payments

        ## Decision 1: Retry

        Retry twice.
        Superseded-by: [[pay-adr/D2]]

        ## Decision 2: Backoff
        Superseded-by: [[pay-adr/D3]]

        Back off.

        ## Decision 3: Jitter

        Wait a random time.

        ### Why

        Hosts that fail together retry together.

        ## Decision 4: Loop A
        Superseded-by: [[pay-adr/D5]]

        ## Decision 5: Loop B
        Superseded-by: [[pay-adr/D4]]

        ## Notes

        Not part of any decision.
        """;

    private static DocGraph Graph(string text) => DocketRun.Check(["docs/pay.md"], _ => text, new CheckOptions());

    private static string Body(string id) => Graph(Adr).Decisions.Single(d => d.Id == id).Body;

    private static string Render(params string[] targets) =>
        Why.RenderWithBodies(Why.Explain(Graph(Adr), targets.Select((t, i) => new Citation("src/a.cs", i + 1, t))));

    [Fact]
    public void A_body_is_the_section_after_the_heading_without_the_blank_lines_around_it() =>
        (Body("pay-adr/D1"), Body("pay-adr/D2")).Should().Be(
            ("Retry twice.\nSuperseded-by: [[pay-adr/D2]]", "Superseded-by: [[pay-adr/D3]]\n\nBack off."));

    [Fact]
    public void A_body_keeps_its_subsections_and_stops_at_the_next_heading_at_its_level() =>
        Body("pay-adr/D3").Should().Be("Wait a random time.\n\n### Why\n\nHosts that fail together retry together.");

    [Fact]
    public void A_setext_heading_keeps_its_underline_out_of_the_body() =>
        Graph("---\nid: x\ntype: adr\n---\n# X\n\nDecision 1: Pick\nacross two lines\n----------------\n\nThe text.\n")
            .Decisions.Single().Body.Should().Be("The text.");

    [Fact]
    public void A_setext_decision_that_follows_does_not_leak_its_title_into_the_body_before_it() =>
        Graph("---\nid: x\ntype: adr\n---\n# X\n\n## Decision 1: Pick\n\nThe text.\n\nDecision 2: Next\nacross two lines\n----------------\n\nMore.\n")
            .Decisions.Select(d => d.Body).Should().Equal("The text.", "More.");

    [Fact]
    public void A_body_keeps_trailing_whitespace_inside_it() =>
        Graph("---\nid: x\ntype: adr\n---\n# X\n\n## Decision 1: Pick\n  \nA hard break  \nnext line\n\t\n")
            .Decisions.Single().Body.Should().Be("A hard break  \nnext line");

    [Fact]
    public void A_superseded_citation_prints_its_own_text_then_the_text_of_the_decision_in_force() =>
        Render("pay-adr/D1").Should().Be(
            """
            src/a.cs:1: pay-adr/D1 "Decision 1: Retry" (docs/pay.md, accepted)
                superseded; now pay-adr/D3 "Decision 3: Jitter"

                pay-adr/D1:
                    Retry twice.
                    Superseded-by: [[pay-adr/D2]]

                pay-adr/D3:
                    Wait a random time.

                    ### Why

                    Hosts that fail together retry together.
            """.ReplaceLineEndings("\n"));

    [Fact]
    public void A_decision_cited_again_is_not_printed_again() =>
        Render("pay-adr/D3", "pay-adr/D3").Should().EndWith(
            "together retry together.\n\nsrc/a.cs:2: pay-adr/D3 \"Decision 3: Jitter\" (docs/pay.md, accepted)");

    [Fact]
    public void A_chain_that_loops_prints_only_the_cited_decision() =>
        Render("pay-adr/D4").Should().Contain("pay-adr/D4:").And.NotContain("pay-adr/D5:");

    [Fact]
    public void A_citation_with_no_decision_prints_its_line_alone() =>
        Render("pay-adr", "gone").Should().Be("src/a.cs:1: pay-adr (docs/pay.md, accepted)\nsrc/a.cs:2: gone: names no document");

    // Plain prose, so no generated line is markdown structure: a heading, a setext underline, a fence or a list.
    private static readonly Gen<string> Prose =
        Gen.OneOf(Gen.Const(""), Gen.Const("  "), Gen.Char['a', 'z'].Array[1, 8].Select(a => new string(a) + " end"));

    [Fact]
    public void A_body_is_the_prose_written_under_the_heading()
    {
        Prose.Array[0, 8].Sample(lines =>
        {
            var written = string.Join('\n', lines);
            var doc = $"---\nid: x\ntype: adr\n---\n# X\n\n## Decision 1: Pick\n{written}\n\n## Decision 2: Next\n";
            var expected = lines.SkipWhile(string.IsNullOrWhiteSpace).Reverse().SkipWhile(string.IsNullOrWhiteSpace).Reverse();
            Graph(doc).Decisions.Single(d => d.Number == 1).Body.Should().Be(string.Join('\n', expected));
        });
    }
}
