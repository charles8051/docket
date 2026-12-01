using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Which decisions code cites: the graph's back-references and the uncited report. Pure.</summary>
public sealed class CoverageTests
{
    private const string Adr = """
        ---
        id: pay-adr
        type: adr
        status: Accepted
        ---
        # Pay

        ## Decision 1: Retry
        Superseded-by: [[pay-adr/D2]]

        ## Decision 2: Backoff

        ## Decision 3: Timeout

        ## Decision 4: Logging
        """;

    private const string Draft = "---\nid: draft-adr\ntype: adr\nstatus: proposed\n---\n# Draft\n\n## Decision 1: Maybe\n";

    private const string Guide = "---\nid: guide\ntype: guide\n---\n# Guide\n\n## Decision 1: Not a record\n";

    private static DocGraph Graph(Dictionary<string, string> code)
    {
        var files = new Dictionary<string, string>(code) { ["docs/pay.md"] = Adr, ["docs/draft.md"] = Draft, ["docs/guide.md"] = Guide };
        return DocketRun.Check(files.Keys.ToList(), p => files[p], new CheckOptions(Citations: ["src/"]));
    }

    [Fact]
    public void A_decision_lists_the_citations_that_name_it_in_path_and_line_order()
    {
        var graph = Graph(new() { ["src/b.cs"] = "// [[pay-adr/D2]]\n", ["src/a.cs"] = "x\n// [[pay-adr/D2]]\n// [[pay-adr/D2]]\n" });

        graph.Decisions.Single(d => d.Id == "pay-adr/D2").CitedBy.Select(c => $"{c.Path}:{c.Line}")
            .Should().Equal("src/a.cs:2", "src/a.cs:3", "src/b.cs:1");
        graph.Decisions.Single(d => d.Id == "pay-adr/D3").CitedBy.Should().BeEmpty();
    }

    [Fact]
    public void A_doc_lists_citations_of_the_whole_doc_and_they_do_not_count_for_its_decisions()
    {
        var graph = Graph(new() { ["src/a.cs"] = "// [[pay-adr]]\n" });

        graph.Docs.Single(d => d.Id == "pay-adr").CitedBy.Should().ContainSingle().Which.Path.Should().Be("src/a.cs");
        graph.Decisions.Should().OnlyContain(d => d.CitedBy.Count == 0);
    }

    [Fact]
    public void A_citation_that_resolves_to_nothing_is_on_no_node()
    {
        var graph = Graph(new() { ["src/a.cs"] = "// [[pay-adr/D9]]\n" });
        graph.Decisions.Should().OnlyContain(d => d.CitedBy.Count == 0);
        graph.Docs.Should().OnlyContain(d => d.CitedBy.Count == 0);
    }

    [Fact]
    public void Uncited_lists_live_decisions_with_no_citation()
    {
        var graph = Graph(new() { ["src/a.cs"] = "// [[pay-adr/D2]]\n" });

        Coverage.Uncited(graph, []).Select(u => Coverage.Render(u.Doc, u.Decision)).Should().Equal(
            "docs/draft.md: draft-adr/D1 \"Decision 1: Maybe\" (proposed)",
            "docs/pay.md: pay-adr/D3 \"Decision 3: Timeout\" (Accepted)",
            "docs/pay.md: pay-adr/D4 \"Decision 4: Logging\" (Accepted)");
    }

    [Fact]
    public void Uncited_filters_by_status_ignoring_case()
    {
        var graph = Graph(new() { ["src/a.cs"] = "// [[pay-adr/D2]]\n" });

        Coverage.Uncited(graph, ["accepted"]).Select(u => u.Decision.Id).Should().Equal("pay-adr/D3", "pay-adr/D4");
        Coverage.Uncited(graph, ["proposed", "ACCEPTED"]).Should().HaveCount(3);
        Coverage.Uncited(graph, ["rejected"]).Should().BeEmpty();
    }
}
