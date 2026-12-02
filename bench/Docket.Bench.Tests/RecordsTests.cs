using Docket.Bench.Core;
using Docket.Core;
using FluentAssertions;

namespace Docket.Bench.Tests;

public class RecordsTests
{
    private const string Adr = """
        ---
        id: delivery-adr
        type: adr
        ---

        # Delivery

        ## Decision 1: Jitter

        ## Decision 2: Cap
        {0}
        ## Decision 3: Bigger cap
        """;

    private static DocGraph Graph(string superseded, string code = "") =>
        DocketRun.Check(
            ["docs/adr/0001-delivery.md", "src/a.cs"],
            p => p.EndsWith(".md", StringComparison.Ordinal) ? string.Format(System.Globalization.CultureInfo.InvariantCulture, Adr, superseded) : code,
            new CheckOptions(Citations: ["src/"])
        );

    [Fact]
    public void An_unchanged_decision_holds() => Records.State(Graph(""), "delivery-adr/D2").Should().Be(RecordState.Holds);

    [Fact]
    public void A_decision_superseded_by_one_that_exists_is_superseded() =>
        Records.State(Graph("\nSuperseded-by: [[delivery-adr/D3]]\n", "// [[delivery-adr/D3]]\n"), "delivery-adr/D2").Should().Be(RecordState.Superseded);

    [Fact]
    public void A_superseded_decision_code_still_cites_has_a_stale_citation() =>
        Records.State(Graph("\nSuperseded-by: [[delivery-adr/D3]]\n", "// [[delivery-adr/D2]]\n"), "delivery-adr/D2").Should().Be(RecordState.StaleCitation);

    [Fact]
    public void A_successor_that_does_not_resolve_counts_as_removed() =>
        Records.State(Graph("\nSuperseded-by: [[delivery-adr/D9]]\n"), "delivery-adr/D2").Should().Be(RecordState.Removed);

    [Fact]
    public void A_missing_decision_is_removed() => Records.State(Graph(""), "delivery-adr/D7").Should().Be(RecordState.Removed);
}
