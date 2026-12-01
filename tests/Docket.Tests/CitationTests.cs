using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Citations of decisions in source code: which text counts, and how each one is checked. Pure.</summary>
public sealed class CitationTests
{
    private const string Adr = """
        ---
        id: pay-adr
        type: adr
        ---
        # Payments

        ## Decision 1: Retry twice
        Superseded-by: [[pay-adr/D2]]

        ## Decision 2: Retry with backoff
        """;

    private static readonly CheckOptions Cited = new(Citations: ["src/"]);

    private static DocGraph Check(Dictionary<string, string> files, CheckOptions? options = null) =>
        DocketRun.Check(files.Keys.ToList(), p => files[p], options ?? Cited);

    private static IEnumerable<string> Targets(string text) => Citations.Scan("x", text).Select(c => c.Target);

    [Theory]
    [InlineData("// [[pay-adr/D2]]")]
    [InlineData("x = 1; // retries follow [[pay-adr/D2]]")]
    [InlineData("# [[pay-adr/D2]]")]
    [InlineData("-- [[pay-adr/D2]]")]
    [InlineData("/* [[pay-adr/D2]] */")]
    [InlineData("   * [[pay-adr/D2]]")]
    [InlineData("<!-- [[pay-adr/D2]] -->")]
    [InlineData("/// <remarks>[[ pay-adr/D2 ]]</remarks>")]
    [InlineData(@"var url = ""https://example.test""; // [[pay-adr/D2]]")]
    [InlineData("const c = '\"'; // [[pay-adr/D2]]")]
    public void A_ref_in_a_comment_is_a_citation(string line) => Targets(line).Should().Equal("pay-adr/D2");

    [Theory]
    [InlineData("var x = [[a]];")]
    [InlineData("df[[cols]]")]
    [InlineData("s = \"[[a]]\" // trailing")]
    [InlineData("// [[Not A Ref]]")]
    [InlineData("// [[a|b]]")]
    [InlineData(@"var url = ""https://example.test/[[missing]]"";")]
    [InlineData(@"color = ""#fff [[a]]""")]
    [InlineData("const url = 'https://example.test/[[missing]]';")]
    [InlineData("const url = `https://example.test/[[missing]]`;")]    [InlineData(@"s = ""a \"" // [[a]]""")]
    public void Text_outside_a_comment_or_not_shaped_like_a_ref_is_not_a_citation(string line) => Targets(line).Should().BeEmpty();

    [Fact]
    public void A_line_number_is_one_based_and_survives_crlf() =>
        Citations.Scan("x", "a\r\nb\r\n// [[pay-adr]] and [[spec/D1]]\r\n").Should().Equal(
            new Citation("x", 3, "pay-adr"),
            new Citation("x", 3, "spec/D1"));

    [Fact]
    public void A_binary_file_has_no_citations() => Targets("// [[a]]\0").Should().BeEmpty();

    [Fact]
    public void A_citation_that_resolves_is_in_the_graph()
    {
        var graph = Check(new() { ["docs/pay.md"] = Adr, ["src/Pay.cs"] = "// [[pay-adr/D2]]\nclass Pay {}\n" });

        graph.Diagnostics.Should().BeEmpty();
        graph.Citations.Should().Equal(new Citation("src/Pay.cs", 1, "pay-adr/D2"));
    }

    [Fact]
    public void A_citation_of_a_missing_doc_or_decision_is_an_error_on_the_source_file()
    {
        var graph = Check(new() { ["docs/pay.md"] = Adr, ["src/Pay.cs"] = "// [[nope]]\n// [[pay-adr/D9]]\n" });

        graph.Diagnostics.Select(d => (d.Code, d.Path, d.Line, d.Severity)).Should().Equal(
            ("DK010", "src/Pay.cs", 1, Severity.Error),
            ("DK011", "src/Pay.cs", 2, Severity.Error));
        graph.Citations.Should().BeEmpty();
        graph.Diagnostics[0].Identity.Should().Be("DK010::src/Pay.cs::nope");
    }

    [Fact]
    public void A_citation_of_a_superseded_decision_warns_and_names_the_successor()
    {
        var graph = Check(new() { ["docs/pay.md"] = Adr, ["src/Pay.cs"] = "// [[pay-adr/D1]]\n" });

        var d = graph.Diagnostics.Should().ContainSingle().Subject;
        (d.Code, d.Severity, d.Path).Should().Be(("DK013", Severity.Warning, "src/Pay.cs"));
        d.Message.Should().Contain("pay-adr/D2");
        graph.Citations.Should().Equal(new Citation("src/Pay.cs", 1, "pay-adr/D1"));
    }

    [Fact]
    public void Only_the_configured_paths_are_read_and_never_markdown()
    {
        var files = new Dictionary<string, string>
        {
            ["docs/pay.md"] = Adr,
            ["src/notes.md"] = "<!-- [[pay-adr/D2]] -->\n",
            ["vendor/x.js"] = "// [[nope]]\n",
            ["src/Pay.cs"] = "// [[pay-adr/D2]]\n",
        };
        var read = new List<string>();
        var graph = DocketRun.Check(files.Keys.ToList(), p => { read.Add(p); return files[p]; }, Cited);

        read.Should().NotContain("vendor/x.js");
        graph.Diagnostics.Should().NotContain(d => d.Path == "vendor/x.js");
        graph.Citations.Should().Equal(new Citation("src/Pay.cs", 1, "pay-adr/D2"));
    }

    [Fact]
    public void Without_the_setting_no_source_file_is_read()
    {
        var files = new Dictionary<string, string> { ["docs/pay.md"] = Adr, ["src/Pay.cs"] = "// [[nope]]\n" };
        var read = new List<string>();
        var graph = DocketRun.Check(files.Keys.ToList(), p => { read.Add(p); return files[p]; }, new CheckOptions());

        read.Should().Equal("docs/pay.md");
        graph.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void The_config_carries_citation_paths_into_the_options()
    {
        DocketConfig.Parse("""{ "citations": ["src/", "build.ps1"] }""").ToOptions().Citations.Should().Equal("src/", "build.ps1");
        var blank = () => DocketConfig.Parse("""{ "citations": [" "] }""");
        blank.Should().Throw<FormatException>();
    }
}
