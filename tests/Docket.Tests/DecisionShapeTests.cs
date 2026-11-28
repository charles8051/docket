using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Which headings declare a decision, and which numbered headings are reported as not declaring one. Pure.</summary>
public sealed class DecisionShapeTests
{
    private static global::Docket.Core.DocGraph Run(string body)
    {
        var text = $"---\nid: a\ntype: adr\n---\n\n# A\n\n{body}\n";
        return DocketRun.Check(["docs/a.md"], _ => text, new CheckOptions());
    }

    [Theory]
    [InlineData("## Decision 1 — Foo")]
    [InlineData("## Decision 1 - Foo")]
    [InlineData("## Decision 1: Foo")]
    [InlineData("## Decision 1. Foo")]
    [InlineData("## Decision 1, amended")]
    [InlineData("## Decision 1 (added 2026-01-01)")]
    [InlineData("## Decision 1")]
    public void A_number_followed_by_a_separator_or_nothing_declares_a_decision(string heading)
    {
        var graph = Run(heading);
        graph.Decisions.Should().ContainSingle().Which.Id.Should().Be("a/D1");
        graph.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("### Decision 23 is a layering inversion")]
    [InlineData("## Decision 4 stands")]
    public void A_number_followed_by_prose_is_a_heading_about_a_decision(string heading)
    {
        var graph = Run(heading);
        graph.Decisions.Should().BeEmpty();
        graph.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("### 1. Reuse the substrate")]
    [InlineData("### 1 — Reuse the substrate")]
    [InlineData("#### 2: Reuse the substrate")]
    public void A_numbered_subheading_under_a_decision_section_is_a_warning(string heading)
    {
        var graph = Run($"## Decision\n\n{heading}\n\nText.");
        graph.Decisions.Should().BeEmpty();
        var finding = graph.Diagnostics.Should().ContainSingle().Subject;
        finding.Code.Should().Be("DK033");
        finding.Severity.Should().Be(Severity.Warning);
    }

    [Fact]
    public void A_numbered_subheading_under_any_other_section_is_not_reported()
    {
        var graph = Run("## Consequences\n\n### 1. Faster\n\n## Decisions\n\n### Context\n\n#### 1. Not direct\n");
        graph.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void A_section_number_in_front_of_a_decision_number_is_a_warning_under_any_section()
    {
        var graph = Run("## Amendment 1\n\n### §1 — Decision 17: the server is a shell\n");
        graph.Decisions.Should().BeEmpty();
        graph.Diagnostics.Should().ContainSingle().Which.Code.Should().Be("DK033");
    }

    [Theory]
    [InlineData("### 1. Decision 4's rationale is inverted")]
    [InlineData("### 15. Decision 5 argues one precedence and ships the converse")]
    public void A_numbered_finding_about_a_decision_is_not_reported(string heading)
    {
        var graph = Run($"## Findings\n\n{heading}\n");
        graph.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void A_numbered_decision_section_is_itself_a_decision_and_its_subheadings_are_not_reported()
    {
        var graph = Run("## Decision 23 — Time\n\n### 1. Durations are monotonic\n");
        graph.Decisions.Should().ContainSingle().Which.Id.Should().Be("a/D23");
        graph.Diagnostics.Should().BeEmpty();
    }
}
