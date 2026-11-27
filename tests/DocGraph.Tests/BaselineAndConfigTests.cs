using DocGraph.Core;
using FluentAssertions;

namespace DocGraph.Tests;

/// <summary>The ratchet and the repo config: pure, on strings.</summary>
public sealed class BaselineAndConfigTests
{
    [Fact]
    public void A_baseline_round_trips_and_ignores_comments_and_blank_lines()
    {
        var text = Baseline.Render(["DG020::b.md::x", "DG020::a.md::y"]);
        text.Should().StartWith("#");
        Baseline.Parse(text).Should().Equal("DG020::a.md::y", "DG020::b.md::x");
        Baseline.Parse("\r\n# note\r\n  DG001::a.md::frontmatter  \r\n\r\n").Should().Equal("DG001::a.md::frontmatter");
    }

    [Fact]
    public void A_matching_baseline_is_clean()
    {
        Baseline.Compare(["a", "b"], ["b", "a"]).Clean.Should().BeTrue();
    }

    [Fact]
    public void A_new_error_and_a_fixed_error_are_both_reported()
    {
        var comparison = Baseline.Compare(found: ["a", "new"], expected: ["a", "fixed"]);
        comparison.Added.Should().Equal("new");
        comparison.Removed.Should().Equal("fixed");
        comparison.Clean.Should().BeFalse();
    }

    /// <summary>A set comparison would call one error becoming two "no change". The multiset does not.</summary>
    [Fact]
    public void One_error_becoming_two_is_a_change()
    {
        Baseline.Compare(["a", "a"], ["a"]).Added.Should().Equal("a");
        Baseline.Compare(["a"], ["a", "a"]).Removed.Should().Equal("a");
    }

    [Fact]
    public void Errors_are_the_error_identities_of_a_graph_not_its_warnings()
    {
        var docs = new Dictionary<string, string> { ["docs/a.md"] = "# A\n\n[x](gone.md) [y](../../out.md)\n" };
        var graph = DocGraphRun.Check(docs.Keys.ToList(), p => docs[p], new CheckOptions());
        Baseline.Errors(graph).Should().Equal("DG020::docs/a.md::gone.md");
    }

    [Fact]
    public void A_type_rule_wins_over_the_convention()
    {
        var options = new CheckOptions(TypeRules: [new TypeRule("handbook/", "runbook"), new TypeRule("docs/adr/odd.md", "guide")]);
        options.TypeOf("handbook/oncall.md").Should().Be("runbook");
        options.TypeOf("docs/adr/odd.md").Should().Be("guide");
        options.TypeOf("docs/adr/0001-x.md").Should().Be("adr");
    }

    [Fact]
    public void Migration_writes_the_type_a_rule_gives()
    {
        var docs = new Dictionary<string, string> { ["handbook/oncall.md"] = "# On call\n" };
        var options = new CheckOptions(TypeRules: [new TypeRule("handbook/", "runbook")]);
        var plan = Migration.PlanFor(DocGraphRun.Check(docs.Keys.ToList(), p => docs[p], options), p => docs[p], options);
        plan.Changes.Single().Type.Should().Be("runbook");
    }

    [Fact]
    public void The_config_reads_every_field()
    {
        var config = DocGraphConfig.Parse(
            """
            {
              "requireFrontmatter": true,
              "baseline": ".docgraph-baseline.txt",
              "frontmatterExempt": [ { "path": "vendor/", "reason": "third party" } ],
              "typeRules": [ { "path": "handbook/", "type": "runbook" } ]
            }
            """
        );
        config.RequireFrontmatter.Should().BeTrue();
        config.Baseline.Should().Be(".docgraph-baseline.txt");
        var options = config.ToOptions();
        options.IsExempt("vendor/x.md").Should().BeTrue();
        options.TypeOf("handbook/a.md").Should().Be("runbook");
    }

    [Theory]
    [InlineData("""{ "typeRules": [ { "path": "x/", "type": "memo" } ] }""")]
    [InlineData("""{ "typeRules": [ { "path": "x/" } ] }""")]
    [InlineData("""{ "requireFrontmater": true }""")]
    public void A_bad_config_fails_loudly(string json)
    {
        var parse = () => DocGraphConfig.Parse(json);
        parse.Should().Throw<FormatException>();
    }

    [Fact]
    public void An_empty_config_is_the_defaults()
    {
        var config = DocGraphConfig.Parse("{}");
        config.Should().BeEquivalentTo(DocGraphConfig.Empty);
    }
}
