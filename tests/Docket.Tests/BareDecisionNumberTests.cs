using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>DK014: a decision number written after a citation, outside brackets. Pure.</summary>
public sealed class BareDecisionNumberTests
{
    private const string Adr = """
        ---
        id: pay-adr
        type: adr
        ---
        # Payments

        ## Decision 1: Retry

        ## Decision 2: Backoff

        ## Decision 3: Jitter

        ## Decision 4: Idempotency

        ## Decision 15: Keys
        """;

    private static IEnumerable<int> Numbers(string text) => Citations.BareNumbers("x", text).Select(b => b.Number);

    private static IReadOnlyList<Diagnostic> Dk014(string code)
    {
        var files = new Dictionary<string, string> { ["docs/pay.md"] = Adr, ["src/a.cs"] = code };
        return DocketRun.Check(files.Keys.ToList(), p => files[p], new CheckOptions(Citations: ["src/"]))
            .Diagnostics.Where(d => d.Code == "DK014").ToList();
    }

    [Theory]
    [InlineData("// [[pay-adr/D4]] + 15", new[] { 15 })]
    [InlineData("// see [[pay-adr/D1]], 2 and 3.", new[] { 2, 3 })]
    [InlineData("// ([[pay-adr/D1]] & D3)", new[] { 3 })]
    [InlineData("// [[pay-adr/D1]]/2", new[] { 2 })]
    [InlineData("/// the [[pay-adr/D1]], [[pay-adr/D3]],\n/// 4 and 15). Pure.", new[] { 4, 15 })]
    [InlineData(" * [[pay-adr/D1]] and\n * 2", new[] { 2 })]
    [InlineData("/* [[pay-adr/D1]] and\n * 2 */", new[] { 2 })]
    [InlineData("/* [[pay-adr/D1]] + 2 */", new[] { 2 })]
    [InlineData("<!-- [[pay-adr/D1]] + 2 -->", new[] { 2 })]
    [InlineData("// [[pay-adr/D1]] + 2!", new[] { 2 })]
    [InlineData("// {[[pay-adr/D1]] + 2}", new[] { 2 })]
    [InlineData("// [[pay-adr/D1]] + 2? Maybe.", new[] { 2 })]
    [InlineData("// [[pay-adr/D1]] + 2.", new[] { 2 })]
    public void A_number_joined_to_a_citation_is_found(string text, int[] expected) =>
        Numbers(text).Should().Equal(expected);

    [Theory]
    [InlineData("// [[pay-adr/D1]] and 2 others")]
    [InlineData("// [[pay-adr/D1]], 2026-08-03")]
    [InlineData("// [[pay-adr/D1]], S8")]
    [InlineData("// [[pay-adr/D1]] (#265)")]
    [InlineData("// [[pay-adr/D1]], [[pay-adr/D2]]")]
    [InlineData("// [[pay-adr]], 2")]
    [InlineData("// [[pay-adr/D1]] retries 3 times")]
    [InlineData("// [[pay-adr/D1]], P-256")]
    [InlineData("// [[pay-adr/D1]] + 2.5")]
    [InlineData("// [[pay-adr/D1]], 2:30")]
    [InlineData("// [[pay-adr/D1]],\nvar x = 2;")]
    [InlineData("var s = \"[[pay-adr/D1]], 2\";")]
    public void Other_numbers_are_not_found(string text) => Numbers(text).Should().BeEmpty();

    [Fact]
    public void A_number_naming_a_decision_is_a_warning_on_the_citation_line()
    {
        var d = Dk014("a\n// [[pay-adr/D4]] + 15\n").Should().ContainSingle().Subject;
        d.Severity.Should().Be(Severity.Warning);
        d.Path.Should().Be("src/a.cs");
        d.Line.Should().Be(2);
        d.Subject.Should().Be("pay-adr/D15");
        d.Message.Should().Contain("write [[pay-adr/D15]]");
    }

    [Fact]
    public void A_number_naming_no_decision_is_not_reported() =>
        Dk014("// [[pay-adr/D4]], 7\n").Should().BeEmpty();

    [Fact]
    public void A_number_also_cited_on_its_line_is_not_reported() =>
        Dk014("// [[pay-adr/D1]], 2 [[pay-adr/D2]]\n").Should().BeEmpty();

    [Fact]
    public void Scanning_any_text_never_throws() =>
        Gen.String.Sample(s => Citations.BareNumbers("x", "// [[pay-adr/D1]]" + s).Count >= 0);
}
