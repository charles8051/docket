using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Where a `Superseded-by:` line counts, and what a superseded decision lets a later change do. Pure.</summary>
public sealed class SupersessionTests
{
    private static global::Docket.Core.DocGraph Graph(string body)
    {
        var text = $"---\nid: a\ntype: feature-adr\n---\n\n# ADR\n\n{body}";
        return DocketRun.Check(["docs/a.md"], _ => text, new CheckOptions());
    }

    private static string? SupersededBy(string body, int number) =>
        Graph(body).Decisions.Single(d => d.Number == number).SupersededBy;

    [Fact]
    public void A_superseded_by_line_in_a_fenced_block_does_not_supersede()
    {
        var body = "## Decision 1 — Keep it\n\nAn example:\n\n```markdown\nSuperseded-by: [[a/D2]]\n```\n\n## Decision 2 — Other\n";
        SupersededBy(body, 1).Should().BeNull();
    }

    [Fact]
    public void A_superseded_by_line_in_an_indented_block_does_not_supersede()
    {
        var body = "## Decision 1 — Keep it\n\nAn example:\n\n    Superseded-by: [[a/D2]]\n\n## Decision 2 — Other\n";
        SupersededBy(body, 1).Should().BeNull();
    }

    [Fact]
    public void A_superseded_by_line_after_a_fenced_block_still_supersedes()
    {
        var body = "## Decision 1 — Old\n\n```\ncode\n```\n\nSuperseded-by: [[a/D2]]\n\n## Decision 2 — New\n";
        SupersededBy(body, 1).Should().Be("a/D2");
    }

    [Fact]
    public void A_nested_decisions_superseded_by_line_is_its_own()
    {
        var body = "## Decision 1 — Parent\n\nText.\n\n### Decision 2 — Child\n\nSuperseded-by: [[a/D3]]\n\n## Decision 3 — New\n";
        SupersededBy(body, 1).Should().BeNull();
        SupersededBy(body, 2).Should().Be("a/D3");
    }

    [Fact]
    public void A_non_decision_subheading_stays_inside_its_decisions_section()
    {
        var body = "## Decision 1 — Old\n\n### Why\n\nSuperseded-by: [[a/D2]]\n\n## Decision 2 — New\n";
        SupersededBy(body, 1).Should().Be("a/D2");
    }

    private static string Adr(string body) => $"---\nid: a\ntype: feature-adr\n---\n\n# ADR\n\n{body}";

    private static IReadOnlyList<Diagnostic> Compare(string before, string after)
    {
        global::Docket.Core.DocGraph G(string body) => DocketRun.Check(["docs/a.md"], _ => Adr(body), new CheckOptions());
        return Permanence.Check(G(before), G(after), "main");
    }

    [Fact]
    public void Rewording_a_successor_that_shares_the_superseded_title_is_allowed()
    {
        var before = "## Decision 1 — Retry policy\n\nSuperseded-by: [[a/D2]]\n\n## Decision 2 — Retry policy\n\nText.\n";
        var after = "## Decision 1 — Retry policy\n\nSuperseded-by: [[a/D2]]\n\n## Decision 2 — Retry policy with jitter\n\nText.\n";
        Compare(before, after).Should().BeEmpty();
    }

    [Fact]
    public void Moving_a_title_to_a_number_that_held_another_title_is_still_DK041()
    {
        var before = "## Decision 1 — Retry policy\n\nText.\n\n## Decision 2 — Backoff\n\nText.\n";
        var after = "## Decision 1 — Something else\n\nText.\n\n## Decision 2 — Retry policy\n\nText.\n";
        Compare(before, after).Should().Contain(d => d.Code == "DK041" && d.Subject == "a/D1");
    }
}
