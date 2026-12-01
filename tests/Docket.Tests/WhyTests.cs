using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>What `docket why` says about each citation. Pure.</summary>
public sealed class WhyTests
{
    private const string Adr = """
        ---
        id: pay-adr
        type: adr
        status: accepted
        ---
        # Payments

        ## Decision 1: Retry
        Superseded-by: [[pay-adr/D2]]

        ## Decision 2: Backoff
        Superseded-by: [[pay-adr/D3]]

        ## Decision 3: Jitter

        ## Decision 4: Old idea
        Superseded-by: [[other]]

        ## Decision 5: Loop A
        Superseded-by: [[pay-adr/D6]]

        ## Decision 6: Loop B
        Superseded-by: [[pay-adr/D5]]

        ## Decision 7: Before a gap
        Superseded-by: [[pay-adr/D8]]

        ## Decision 8: Gap
        Superseded-by: [[pay-adr/D99]]
        """;

    private const string Other = "---\nid: other\ntype: spec\n---\n# Other\n";

    private static string Explain(string target)
    {
        var docs = new Dictionary<string, string> { ["docs/pay.md"] = Adr, ["docs/other.md"] = Other };
        var graph = DocketRun.Check(docs.Keys.ToList(), p => docs[p], new CheckOptions());
        return Why.Render(Why.Explain(graph, [new Citation("src/a.cs", 7, target)]).Single());
    }

    [Fact]
    public void A_live_decision_shows_its_title_doc_and_status() =>
        Explain("pay-adr/D3").Should().Be("src/a.cs:7: pay-adr/D3 \"Decision 3: Jitter\" (docs/pay.md, accepted)");

    [Fact]
    public void A_superseded_decision_names_the_live_end_of_its_chain() =>
        Explain("pay-adr/D1").Should().Be(
            "src/a.cs:7: pay-adr/D1 \"Decision 1: Retry\" (docs/pay.md, accepted)\n    superseded; now pay-adr/D3 \"Decision 3: Jitter\"");

    [Fact]
    public void A_decision_superseded_by_a_whole_doc_names_that_doc() =>
        Explain("pay-adr/D4").Should().EndWith("\n    superseded; now other");

    [Fact]
    public void A_supersession_cycle_stops_and_says_so() =>
        Explain("pay-adr/D5").Should().EndWith("\n    superseded; the chain loops back to pay-adr/D5");

    [Fact]
    public void A_chain_that_ends_in_nothing_does_not_present_its_last_step_as_live() =>
        Explain("pay-adr/D7").Should().EndWith("\n    superseded; the chain ends at pay-adr/D99, which names nothing");

    [Fact]
    public void Docs_that_claim_the_same_id_still_explain()
    {
        // The second doc to claim an id gets a unique provisional one (DK004), so the graph never repeats an id.
        var docs = new Dictionary<string, string> { ["docs/a.md"] = Other, ["docs/b.md"] = Other };
        var graph = DocketRun.Check(docs.Keys.ToList(), p => docs[p], new CheckOptions());

        graph.Diagnostics.Should().Contain(d => d.Code == "DK004");
        graph.Docs.Select(d => d.Id).Should().OnlyHaveUniqueItems();
        Why.Render(Why.Explain(graph, [new Citation("x.cs", 1, "other")]).Single()).Should().Be("x.cs:1: other (docs/a.md)");
    }

    [Fact]
    public void A_whole_doc_citation_has_no_title() =>
        Explain("other").Should().Be("src/a.cs:7: other (docs/other.md)");

    [Fact]
    public void A_citation_that_resolves_to_nothing_says_why() =>
        (Explain("gone"), Explain("pay-adr/D9")).Should().Be(
            ("src/a.cs:7: gone: names no document", "src/a.cs:7: pay-adr/D9: docs/pay.md has no such decision"));
}
