using FluentAssertions;
using Docket.Core;

namespace Docket.Tests;

/// <summary>Every rule in the doc graph core, on in-memory documents. No filesystem, no git.</summary>
public sealed class CoreTests
{
    private static global::Docket.Core.DocGraph Run(params (string Path, string Text)[] docs) =>
        RunWith(new CheckOptions(), [], docs);

    private static global::Docket.Core.DocGraph RunWith(CheckOptions options, string[] otherFiles, params (string Path, string Text)[] docs)
    {
        var files = docs.Select(d => d.Path).Concat(otherFiles).ToList();
        var texts = docs.ToDictionary(d => d.Path, d => d.Text, StringComparer.Ordinal);
        return DocketRun.Check(files, p => texts[p], options);
    }

    private static string[] Codes(global::Docket.Core.DocGraph graph, Severity severity = Severity.Error) =>
        graph.Diagnostics.Where(d => d.Severity == severity).Select(d => d.Code).ToArray();

    private static string Doc(string id, string type = "guide", string body = "", string extra = "") =>
        $"---\nid: {id}\ntype: {type}\n{extra}---\n\n# Title\n\n{body}\n";

    // ------------------------------------------------------------------ slugs and anchors

    [Theory]
    [InlineData("Decision 1 — A new token SOURCE", "decision-1--a-new-token-source")]
    [InlineData("Release process: first deploy without the old tool", "release-process-first-deploy-without-the-old-tool")]
    [InlineData("snake_case stays", "snake_case-stays")]
    [InlineData("  Trim me  ", "trim-me")]
    [InlineData("Ünïcode letters", "ünïcode-letters")]
    public void Slug_follows_the_github_rule(string heading, string expected) =>
        Slug.Of(heading).Should().Be(expected);

    [Fact]
    public void A_link_to_an_existing_heading_resolves()
    {
        var graph = Run(
            ("docs/a.md", Doc("a", body: "[x](b.md#the-heading) and [y](b.md#code-in-heading)")),
            ("docs/b.md", Doc("b", body: "## The heading\n\n## `code` in heading\n"))
        );
        Codes(graph).Should().BeEmpty();
    }

    [Fact]
    public void A_link_to_a_missing_heading_is_DK021()
    {
        var graph = Run(("docs/a.md", Doc("a", body: "[x](b.md#gone)")), ("docs/b.md", Doc("b", body: "## The heading\n")));
        graph.Diagnostics.Should().ContainSingle(d => d.Code == "DK021" && d.Subject == "b.md#gone");
    }

    [Fact]
    public void A_repeated_heading_gets_a_numbered_anchor()
    {
        var body = "## Notes\n\n## Notes\n";
        Run(("docs/a.md", Doc("a", body: "[x](#notes-1)\n\n" + body))).Diagnostics.Should().NotContain(d => d.Code == "DK021");
        Run(("docs/a.md", Doc("a", body: "[x](#notes-2)\n\n" + body))).Diagnostics.Should().Contain(d => d.Code == "DK021");
    }

    [Fact]
    public void An_explicit_html_anchor_counts()
    {
        var graph = Run(("docs/a.md", Doc("a", body: "<a name=\"pinned\"></a>\n\n[x](#pinned)")));
        Codes(graph).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ file links

    [Fact]
    public void A_link_to_a_missing_file_is_DK020()
    {
        var graph = Run(("docs/a.md", Doc("a", body: "[x](../src/Gone.cs)")));
        graph.Diagnostics.Should().ContainSingle(d => d.Code == "DK020" && d.Subject == "../src/Gone.cs");
    }

    [Fact]
    public void Links_to_existing_files_and_folders_resolve()
    {
        var graph = RunWith(
            new CheckOptions(),
            ["src/Thing.cs", "src/sub/More.cs", "space dir/x.md.txt"],
            ("docs/a.md", Doc("a", body: "[f](../src/Thing.cs) [d](../src/sub/) [r](/src/Thing.cs) [e](../space%20dir/x.md.txt) [q](../src/Thing.cs?plain=1)"))
        );
        Codes(graph).Should().BeEmpty();
    }

    [Fact]
    public void Links_in_code_are_not_links()
    {
        var graph = Run(("docs/a.md", Doc("a", body: "`[x](gone.md)`\n\n```\n[y](gone.md)\n```\n")));
        Codes(graph).Should().BeEmpty();
    }

    [Fact]
    public void Absolute_urls_are_not_checked()
    {
        var graph = Run(("docs/a.md", Doc("a", body: "[x](https://example.com/gone.md) [m](mailto:a@b.c)")));
        Codes(graph).Should().BeEmpty();
    }

    [Theory]
    [InlineData("../src/Thing.cs#L54")]
    [InlineData("../src/Thing.cs#L54-L60")]
    [InlineData("/src/Thing.cs#L3")]
    public void A_line_anchor_on_a_link_to_source_is_DK023(string url)
    {
        var graph = RunWith(new CheckOptions(), ["src/Thing.cs"], ("docs/a.md", Doc("a", body: $"[x]({url})")));
        graph.Diagnostics.Should().ContainSingle(d => d.Code == "DK023" && d.Subject == url && d.Severity == Severity.Error);
    }

    [Theory]
    [InlineData("[x](../src/Thing.cs)")]
    [InlineData("[x](https://github.com/o/r/blob/0123abc/src/Thing.cs#L54)")]
    [InlineData("[x](b.md#l54)")]
    [InlineData("[x](../src/Thing.cs#Lexer)")]
    public void A_permalink_a_plain_file_link_or_a_heading_anchor_is_not_DK023(string link)
    {
        var graph = RunWith(
            new CheckOptions(),
            ["src/Thing.cs"],
            ("docs/a.md", Doc("a", body: link)),
            ("docs/b.md", Doc("b", body: "## L54\n"))
        );
        graph.Diagnostics.Should().NotContain(d => d.Code == "DK023");
    }

    [Fact]
    public void A_link_above_the_repo_root_is_a_DK022_warning_not_an_error()
    {
        var graph = Run(("docs/a.md", Doc("a", body: "[x](../../other-repo/README.md)")));
        Codes(graph).Should().BeEmpty();
        Codes(graph, Severity.Warning).Should().Contain("DK022");
    }

    // ------------------------------------------------------------------ frontmatter and ids

    [Fact]
    public void A_doc_without_frontmatter_gets_a_provisional_id_and_a_DK001_warning()
    {
        var graph = Run(("docs/adr/0022-release-pipeline.md", "# ADR\n"));
        Codes(graph).Should().BeEmpty();
        Codes(graph, Severity.Warning).Should().Equal("DK001");
        graph.Docs.Should().ContainSingle(d => d.Id == "adr-0022" && d.Provisional);
    }

    [Fact]
    public void Require_frontmatter_makes_DK001_an_error()
    {
        var graph = RunWith(new CheckOptions(RequireFrontmatter: true), [], ("docs/a.md", "# A\n"));
        Codes(graph).Should().Equal("DK001");
    }

    [Fact]
    public void Another_tools_frontmatter_is_not_validated()
    {
        var graph = Run(("skills/x/SKILL.md", "---\nname: verify\ndescription: thing\n---\n\n# X\n"));
        Codes(graph).Should().BeEmpty();
        Codes(graph, Severity.Warning).Should().Equal("DK001");
    }

    [Fact]
    public void Invalid_yaml_is_DK002()
    {
        var graph = Run(("docs/a.md", "---\nid: [unclosed\n---\n# A\n"));
        Codes(graph).Should().Contain("DK002");
    }

    [Fact]
    public void Missing_id_or_type_is_DK002()
    {
        Codes(Run(("docs/a.md", "---\ntype: guide\n---\n# A\n"))).Should().Contain("DK002");
        Codes(Run(("docs/a.md", "---\nid: a\n---\n# A\n"))).Should().Contain("DK002");
    }

    [Theory]
    [InlineData("Has-Caps")]
    [InlineData("under_score")]
    [InlineData("-leading")]
    [InlineData("trailing-")]
    [InlineData("double--hyphen")]
    public void A_malformed_id_is_DK003(string id) => Codes(Run(("docs/a.md", Doc(id)))).Should().Contain("DK003");

    [Fact]
    public void A_duplicate_id_is_DK004()
    {
        var graph = Run(("docs/a.md", Doc("same")), ("docs/b.md", Doc("same")));
        graph.Diagnostics.Should().ContainSingle(d => d.Code == "DK004" && d.Path == "docs/b.md");
    }

    [Fact]
    public void An_unknown_type_or_relation_is_DK005()
    {
        Codes(Run(("docs/a.md", Doc("a", type: "memo")))).Should().Contain("DK005");
        Codes(Run(("docs/a.md", Doc("a", extra: "relations:\n  replaces: [b]\n")), ("docs/b.md", Doc("b")))).Should().Contain("DK005");
    }

    [Fact]
    public void A_provisional_id_never_takes_a_declared_one()
    {
        var graph = Run(("docs/notes.md", Doc("notes")), ("other/notes.md", "# Notes\n"));
        graph.Docs.Select(d => d.Id).Should().BeEquivalentTo(["notes", "notes-guide"]);
    }

    [Theory]
    [InlineData("docs/adr/0022-release-pipeline.md", "adr-0022")]
    [InlineData("docs/adr/order-lifecycle.md", "order-lifecycle")]
    [InlineData("docs/feature-specs/search/spec.md", "search")]
    [InlineData("docs/feature-specs/search/adr.md", "search-adr")]
    [InlineData("docs/feature-specs/data-export/incremental-sync.md", "data-export-incremental-sync")]
    [InlineData("docs/service-specs/payments-api/adr.md", "payments-api-adr")]
    [InlineData("deploy/README.md", "deploy-readme")]
    [InlineData("README.md", "readme")]
    [InlineData("docs/qa-checklist.md", "qa-checklist")]
    public void The_id_convention_matches_the_spec(string path, string expected) =>
        IdConvention.Derive(path).Should().Be(expected);

    // ------------------------------------------------------------------ decisions and references

    private const string Adr = "## Decision 1 — Keep it\n\nText.\n\n## Decision 2 — Old\n\nSuperseded-by: [[b-adr/D1]]\n\n## Decision 3 — New\n";

    [Fact]
    public void Decision_headings_become_decision_ids()
    {
        var graph = Run(("docs/b.md", Doc("b-adr", type: "feature-adr", body: "## Decision 1 — Only\n")), ("docs/a.md", Doc("a", type: "feature-adr", body: Adr.Replace("b-adr/D1", "a/D3"))));
        graph.Decisions.Select(d => d.Id).Should().BeEquivalentTo(["a/D1", "a/D2", "a/D3", "b-adr/D1"]);
        graph.Decisions.Single(d => d.Id == "a/D2").SupersededBy.Should().Be("a/D3");
    }

    [Fact]
    public void A_repeated_decision_number_is_DK030()
    {
        var graph = Run(("docs/a.md", Doc("a", type: "feature-adr", body: "## Decision 1 — X\n\n## Decision 1 — Y\n")));
        graph.Diagnostics.Should().ContainSingle(d => d.Code == "DK030" && d.Subject == "D1");
    }

    [Fact]
    public void A_reference_to_a_known_doc_and_decision_resolves()
    {
        var graph = Run(("docs/a.md", Doc("a", body: "See [[b-adr]] and [[b-adr/D1]].")), ("docs/b.md", Doc("b-adr", type: "feature-adr", body: "## Decision 1 — X\n")));
        Codes(graph).Should().BeEmpty();
        graph.Edges.Should().Contain(new Edge("a", "b-adr/D1", "ref"));
    }

    [Fact]
    public void A_reference_to_an_unknown_doc_is_DK010_and_to_an_unknown_decision_DK011()
    {
        var graph = Run(("docs/a.md", Doc("a", body: "[[nope]] [[b-adr/D9]]")), ("docs/b.md", Doc("b-adr", type: "feature-adr", body: "## Decision 1 — X\n")));
        Codes(graph).Should().BeEquivalentTo(["DK010", "DK011"]);
    }

    [Fact]
    public void A_malformed_reference_is_DK003_not_ignored()
    {
        Codes(Run(("docs/a.md", Doc("a", body: "[[Not An Id]]")))).Should().Equal("DK003");
    }

    [Theory]
    [InlineData("[[a/D999999999999999999]]")]
    [InlineData("[[a/D01]]")]
    [InlineData("[[a/D1234567]]")]
    [InlineData("[[a--b]]")]
    public void An_out_of_range_or_malformed_reference_is_DK003_not_a_crash(string body) =>
        Codes(Run(("docs/a.md", Doc("a", body: body)))).Should().Equal("DK003");

    [Fact]
    public void Issue_numbers_may_be_bare_yaml_integers_or_quoted()
    {
        var graph = Run(("docs/a.md", Doc("a", extra: "issues: [620, 2307, \"#12\"]\n")));
        Codes(graph).Should().BeEmpty();
        graph.Docs.Single().Issues.Should().Equal(620, 2307, 12);
    }

    [Fact]
    public void References_in_code_are_ignored()
    {
        Codes(Run(("docs/a.md", Doc("a", body: "`[[nope]]`\n\n```\n[[nope]]\n```\n")))).Should().BeEmpty();
    }

    [Fact]
    public void A_reference_to_a_superseded_decision_is_a_DK013_warning()
    {
        var graph = Run(("docs/b.md", Doc("b-adr", type: "feature-adr", body: Adr)), ("docs/a.md", Doc("a", body: "[[b-adr/D2]]")));
        Codes(graph).Should().BeEmpty();
        graph.Diagnostics.Should().ContainSingle(d => d.Code == "DK013" && d.Path == "docs/a.md");
    }

    [Fact]
    public void A_superseded_by_that_does_not_resolve_is_DK012()
    {
        var graph = Run(("docs/a.md", Doc("a", type: "feature-adr", body: "## Decision 1 — X\n\nSuperseded-by: [[a/D7]]\n")));
        Codes(graph).Should().Equal("DK011");
        var plain = Run(("docs/a.md", Doc("a", type: "feature-adr", body: "## Decision 1 — X\n\nSuperseded-by: Decision 7\n")));
        Codes(plain).Should().Equal("DK012");
    }

    [Fact]
    public void Relations_resolve_or_are_DK012()
    {
        var ok = Run(("docs/a.md", Doc("a", extra: "relations:\n  supersedes: [b, b/D1]\n")), ("docs/b.md", Doc("b", type: "feature-adr", body: "## Decision 1 — X\n")));
        Codes(ok).Should().BeEmpty();
        ok.Edges.Should().Contain(new Edge("a", "b", "relation:supersedes"));

        var bad = Run(("docs/a.md", Doc("a", extra: "relations:\n  implements: [missing]\n")));
        Codes(bad).Should().Equal("DK012");
    }

    // ------------------------------------------------------------------ path resolution

    [Theory]
    [InlineData("docs/a.md", "b.md", "docs/b.md")]
    [InlineData("docs/x/a.md", "../b.md", "docs/b.md")]
    [InlineData("docs/a.md", "/README.md", "README.md")]
    [InlineData("a.md", "./docs/", "docs")]
    [InlineData("docs/a.md", "../../up.md", null)]
    public void Repo_paths_resolve_without_touching_the_filesystem(string from, string link, string? expected) =>
        RepoPath.Resolve(from, link).Should().Be(expected);
}
