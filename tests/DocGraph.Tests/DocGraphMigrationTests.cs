using FluentAssertions;
using DocGraph.Core;

namespace DocGraph.Tests;

/// <summary>Phase 2: the type convention, exemptions, the config file and the frontmatter migration. Pure.</summary>
public sealed class DocGraphMigrationTests
{
    private static global::DocGraph.Core.DocGraph Check(Dictionary<string, string> docs, CheckOptions options) =>
        DocGraphRun.Check(docs.Keys.ToList(), p => docs[p], options);

    [Theory]
    [InlineData("docs/adr/0022-release-pipeline.md", "adr")]
    [InlineData("docs/adr/order-lifecycle.md", "adr")]
    [InlineData("docs/feature-specs/search/spec.md", "feature-spec")]
    [InlineData("docs/feature-specs/search/adr.md", "feature-adr")]
    [InlineData("docs/feature-specs/search/notes.md", "guide")]
    [InlineData("docs/service-specs/payments-api/spec.md", "service-spec")]
    [InlineData("docs/service-specs/payments-api/adr.md", "service-adr")]
    [InlineData("docs/explorations/caching.md", "exploration")]
    [InlineData("docs/templates/feature-spec.md", "template")]
    [InlineData("docs/INDEX.md", "index")]
    [InlineData("deploy/README.md", "runbook")]
    [InlineData("scripts/field-tools/README.md", "runbook")]
    [InlineData("README.md", "guide")]
    public void The_type_convention_matches_the_spec(string path, string expected) =>
        TypeConvention.Of(path).Should().Be(expected);

    [Fact]
    public void A_spec_keeps_a_contested_slug_and_the_exploration_takes_a_suffix()
    {
        var graph = Check(
            new() { ["docs/explorations/rate-limiting.md"] = "# E\n", ["docs/feature-specs/rate-limiting/spec.md"] = "# S\n" },
            new CheckOptions()
        );
        graph.Docs.Single(d => d.Path.Contains("feature-specs")).Id.Should().Be("rate-limiting");
        graph.Docs.Single(d => d.Path.Contains("explorations")).Id.Should().Be("rate-limiting-exploration");
    }

    [Fact]
    public void An_exempt_doc_needs_no_frontmatter_even_when_it_is_required()
    {
        var options = new CheckOptions(RequireFrontmatter: true, FrontmatterExempt: [".claude/", "CLAUDE.md"]);
        var graph = Check(new() { [".claude/skills/x/SKILL.md"] = "# X\n", ["CLAUDE.md"] = "# C\n", ["docs/a.md"] = "# A\n" }, options);
        graph.Diagnostics.Should().ContainSingle(d => d.Code == "DG001").Which.Path.Should().Be("docs/a.md");
    }

    [Fact]
    public void An_exact_exemption_does_not_cover_a_longer_path()
    {
        var options = new CheckOptions(FrontmatterExempt: ["CLAUDE.md"]);
        options.IsExempt("CLAUDE.md").Should().BeTrue();
        options.IsExempt("docs/CLAUDE.md").Should().BeFalse();
        options.IsExempt("CLAUDE.md.bak").Should().BeFalse();
    }

    [Fact]
    public void The_config_file_parses_and_needs_a_reason_for_each_exemption()
    {
        var config = DocGraphConfig.Parse("""{ "requireFrontmatter": true, "frontmatterExempt": [ { "path": ".claude/", "reason": "skills" } ] }""");
        config.RequireFrontmatter.Should().BeTrue();
        config.ToOptions().IsExempt(".claude/skills/a.md").Should().BeTrue();

        var noReason = () => DocGraphConfig.Parse("""{ "frontmatterExempt": [ { "path": ".claude/" } ] }""");
        noReason.Should().Throw<FormatException>();
        var notJson = () => DocGraphConfig.Parse("{ nope");
        notJson.Should().Throw<FormatException>();
    }

    [Fact]
    public void The_cli_flag_can_turn_the_requirement_on_but_not_off()
    {
        DocGraphConfig.Empty.ToOptions(forceRequireFrontmatter: true).RequireFrontmatter.Should().BeTrue();
        new DocGraphConfig(true, null, [], []).ToOptions(forceRequireFrontmatter: false).RequireFrontmatter.Should().BeTrue();
    }

    [Fact]
    public void Migration_prepends_frontmatter_and_keeps_the_body()
    {
        Migration.AddFrontmatter("# Title\n\nBody.\n", "x", "guide").Should().Be("---\nid: x\ntype: guide\n---\n\n# Title\n\nBody.\n");
    }

    [Fact]
    public void Migration_skips_exempt_docs_and_docs_with_another_tools_frontmatter()
    {
        var docs = new Dictionary<string, string>
        {
            [".claude/skills/x/SKILL.md"] = "---\nname: x\n---\n# X\n",
            ["docs/foreign.md"] = "---\nlayout: page\n---\n# F\n",
            ["docs/plain.md"] = "# P\n",
        };
        var options = new CheckOptions(FrontmatterExempt: [".claude/"]);
        var plan = Migration.PlanFor(Check(docs, options), p => docs[p], options);

        plan.Changes.Select(c => c.Path).Should().Equal("docs/plain.md");
        plan.Skipped.Select(s => s.Path).Should().Equal("docs/foreign.md");
    }

    /// <summary>
    /// The property the migration exists for: every id is the one the doc already had, every reference that resolved
    /// still resolves, and nothing is left to migrate.
    /// </summary>
    [Fact]
    public void Migration_keeps_every_id_and_reference_and_is_idempotent()
    {
        var docs = new Dictionary<string, string>
        {
            ["docs/adr/0022-transport.md"] = "# ADR\n\n## Decision 1 — X\n\nSee [[search-adr/D2]] and [the spec](../feature-specs/search/spec.md#purpose).\n",
            ["docs/feature-specs/search/spec.md"] = "# Search\n\n## Purpose\n\nCites [[adr-0022/D1]].\n",
            ["docs/feature-specs/search/adr.md"] = "# Search ADR\n\n## Decision 1 — A\n\n## Decision 2 — B\n",
            ["docs/explorations/search.md"] = "# Survey\n",
        };
        var options = new CheckOptions(RequireFrontmatter: true);
        var before = Check(docs, new CheckOptions());

        var plan = Migration.PlanFor(Check(docs, options), p => docs[p], options);
        plan.Changes.Should().HaveCount(4);
        var migrated = new Dictionary<string, string>(docs);
        foreach (var change in plan.Changes)
            migrated[change.Path] = change.NewText;

        var after = Check(migrated, options);
        after.Diagnostics.Should().BeEmpty();
        after.Docs.Should().OnlyContain(d => !d.Provisional);
        after.Docs.Select(d => (d.Path, d.Id)).Should().BeEquivalentTo(before.Docs.Select(d => (d.Path, d.Id)));
        after.Decisions.Select(d => d.Id).Should().BeEquivalentTo(before.Decisions.Select(d => d.Id));
        after.Edges.Should().BeEquivalentTo(before.Edges);

        Migration.PlanFor(after, p => migrated[p], options).Changes.Should().BeEmpty();
    }
}
