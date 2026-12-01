using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>What `docket delta` reports for one change. Pure.</summary>
public sealed class DeltaTests
{
    private static readonly CheckOptions Cite = new(Citations: ["src/"]);

    private static DocGraph Graph(Dictionary<string, string> files) => DocketRun.Check(files.Keys.ToList(), p => files[p], Cite);

    private static string Run(Dictionary<string, string> before, Dictionary<string, string> after, params string[] changed) =>
        Delta.Render(Delta.Compute(Graph(before), Graph(after), changed.ToHashSet()), "main");

    private static string Adr(string decisions, string relations = "") =>
        $"---\nid: pay-adr\ntype: adr\n{relations}---\n# Pay\n\n{decisions}";

    private const string Spec = "---\nid: pay-spec\ntype: spec\n---\n# Spec\n";

    [Fact]
    public void No_change_renders_nothing()
    {
        var files = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry\n"), ["src/a.cs"] = "// [[pay-adr/D1]]\n" };
        Run(files, files, "src/a.cs").Should().Contain("cites `pay-adr/D1`");
        Run(files, files).Should().BeEmpty();
    }

    [Fact]
    public void An_added_decision_is_listed()
    {
        var before = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry\n") };
        var after = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry\n\n## Decision 2: Backoff\n") };

        var text = Run(before, after);
        text.Should().StartWith(Delta.Marker + "\n## Decision changes\n\nCompared with `main`.\n");
        text.Should().Contain("### Added\n\n- `pay-adr/D2` \"Decision 2: Backoff\"\n");
        text.Should().NotContain("pay-adr/D1");
    }

    [Fact]
    public void A_superseded_decision_lists_the_code_that_still_cites_it()
    {
        var before = new Dictionary<string, string>
        {
            ["docs/pay.md"] = Adr("## Decision 1: Retry\n"),
            ["src/a.cs"] = "x();\n// [[pay-adr/D1]]\n",
        };
        var after = new Dictionary<string, string>
        {
            ["docs/pay.md"] = Adr("## Decision 1: Retry\nSuperseded-by: [[pay-adr/D2]]\n\n## Decision 2: Backoff\n"),
            ["src/a.cs"] = before["src/a.cs"],
        };

        Run(before, after).Should().Contain(
            "### Superseded\n\n- `pay-adr/D1` \"Decision 1: Retry\", by `pay-adr/D2`\n  - still cited at `src/a.cs:2`\n");
    }

    [Fact]
    public void A_decision_already_superseded_at_the_base_is_not_superseded_again()
    {
        var files = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry\nSuperseded-by: [[pay-adr/D2]]\n\n## Decision 2: Backoff\n") };
        var after = new Dictionary<string, string> { ["docs/pay.md"] = files["docs/pay.md"] + "\n## Decision 3: Jitter\n" };
        Run(files, after).Should().NotContain("Superseded");
    }

    [Fact]
    public void A_removed_and_a_retitled_decision_are_listed()
    {
        var before = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry\n\n## Decision 2: Backoff\n") };
        var after = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry twice\n") };

        var text = Run(before, after);
        text.Should().Contain("### Removed\n\n- `pay-adr/D2` \"Decision 2: Backoff\"\n");
        text.Should().Contain("### Retitled\n\n- `pay-adr/D1` \"Decision 1: Retry\" is now \"Decision 1: Retry twice\"\n");
    }

    [Fact]
    public void Rewording_only_case_or_spacing_is_not_a_retitle()
    {
        var before = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry  twice\n") };
        var after = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: retry twice\n") };
        Run(before, after).Should().BeEmpty();
    }

    [Fact]
    public void A_relation_added_or_dropped_is_listed_on_its_doc()
    {
        var before = new Dictionary<string, string>
        {
            ["docs/pay.md"] = Adr("## Decision 1: Retry\n", "relations:\n  related: [pay-spec]\n"),
            ["docs/spec.md"] = Spec,
        };
        var after = new Dictionary<string, string>
        {
            ["docs/pay.md"] = Adr("## Decision 1: Retry\n", "relations:\n  implements: [pay-spec]\n"),
            ["docs/spec.md"] = Spec,
        };

        Run(before, after).Should().Contain("### Relations\n\n- `docs/pay.md` adds implements `pay-spec`, drops related `pay-spec`\n");
    }

    [Fact]
    public void Only_citations_in_changed_files_are_listed_and_superseded_ones_come_first()
    {
        var docs = Adr("## Decision 1: Retry\nSuperseded-by: [[pay-adr/D2]]\n\n## Decision 2: Backoff\n");
        var files = new Dictionary<string, string>
        {
            ["docs/pay.md"] = docs,
            ["src/a.cs"] = "// [[pay-adr/D2]]\n// [[pay-adr/D1]]\n",
            ["src/b.cs"] = "// [[pay-adr/D2]]\n",
        };

        var text = Run(files, files, "src/a.cs");
        text.Should().Contain(
            "### Code in this change that cites a superseded decision\n\n- `src/a.cs:2` cites `pay-adr/D1` \"Decision 1: Retry\", now `pay-adr/D2`\n\n"
            + "### Code in this change that cites a decision\n\n- `src/a.cs:1` cites `pay-adr/D2` \"Decision 2: Backoff\"\n");
        text.Should().NotContain("src/b.cs");
    }

    [Fact]
    public void A_citation_of_a_whole_doc_names_the_doc()
    {
        var files = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry\n"), ["src/a.cs"] = "// [[pay-adr]]\n" };
        Run(files, files, "src/a.cs").Should().Contain("- `src/a.cs:1` cites `pay-adr` (`docs/pay.md`)\n");
    }

    [Fact]
    public void Markdown_in_a_title_and_backticks_in_a_path_are_escaped()
    {
        var before = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry\n") };
        var after = new Dictionary<string, string> { ["docs/pay.md"] = Adr("## Decision 1: Retry\n\n## Decision 2: Use a [link] | pipe ~~x~~ R&D\n"), ["src/x`y.cs"] = "// [[pay-adr/D2]]\n" };

        var text = Run(before, after, "src/x`y.cs");
        text.Should().Contain("\"Decision 2: Use a \\[link\\] \\| pipe \\~\\~x\\~\\~ R\\&D\"");
        text.Should().Contain("``` src/x`y.cs:1 ```".Replace("```", "``"));
    }
}
