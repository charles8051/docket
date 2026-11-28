using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Inputs that once crashed the whole run. Each must produce a graph, never an exception. Pure.</summary>
public sealed class RobustnessTests
{
    private static global::Docket.Core.DocGraph Run(params (string Path, string Text)[] docs)
    {
        var texts = docs.ToDictionary(d => d.Path, d => d.Text, StringComparer.Ordinal);
        return DocketRun.Check(texts.Keys.ToList(), p => texts[p], new CheckOptions());
    }

    private static string Adr(string body) => $"---\nid: a\ntype: adr\n---\n\n# A\n\n{body}\n";

    [Theory]
    [InlineData("## Decision 99999999999 Foo")]
    [InlineData("## Decision 1234567 Foo")]
    [InlineData("## Decision ٣ Foo")]
    [InlineData("## Decision 01 Foo")]
    [InlineData("## Decision 12٣ Foo")]
    public void A_decision_number_out_of_range_is_a_warning_not_a_decision(string heading)
    {
        var graph = Run(("docs/a.md", Adr(heading)));
        graph.Decisions.Should().BeEmpty();
        var finding = graph.Diagnostics.Should().ContainSingle().Subject;
        finding.Code.Should().Be("DK032");
        finding.Severity.Should().Be(Severity.Warning);
    }

    [Theory]
    [InlineData("## Decision 1 — Foo", 1)]
    [InlineData("## Decision 999999: Foo", 999999)]
    [InlineData("## Decision 7", 7)]
    [InlineData("## Decision 0 — The model", 0)]
    public void A_decision_number_in_range_is_a_decision(string heading, int number)
    {
        var graph = Run(("docs/a.md", Adr(heading)));
        graph.Diagnostics.Should().BeEmpty();
        graph.Decisions.Should().ContainSingle().Which.Id.Should().Be($"a/D{number}");
    }

    [Fact]
    public void Two_docs_whose_names_have_no_ascii_letters_get_distinct_ids()
    {
        var graph = Run(("docs/日本.md", "# A\n"), ("docs/中文.md", "# B\n"));
        graph.Docs.Select(d => d.Id).Should().OnlyHaveUniqueItems().And.HaveCount(2);
    }

    [Fact]
    public void A_provisional_id_never_takes_one_a_doc_declared()
    {
        // foo.md derives `foo`, then `foo-guide`, then its whole path, `foo` again: all three are declared or taken.
        var graph = Run(
            ("a.md", "---\nid: foo\ntype: guide\n---\n\n# A\n"),
            ("b.md", "---\nid: foo-guide\ntype: guide\n---\n\n# B\n"),
            ("foo.md", "# Foo\n")
        );
        graph.Docs.Select(d => d.Id).Should().BeEquivalentTo(["foo", "foo-guide", "foo-2"]);
        graph.Docs.Single(d => d.Path == "a.md").Id.Should().Be("foo");
    }
}
