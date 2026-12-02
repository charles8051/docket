using Docket.Bench.Core;
using FluentAssertions;

namespace Docket.Bench.Tests;

public class ArmsTests
{
    private static readonly Dictionary<string, string> Fixture = new(StringComparer.Ordinal)
    {
        [".docket.json"] = "{}",
        ["dotnet-tools.json"] = "{}",
        ["docs/adr/0001-a.md"] = "# A\n\nCited as // [[a/D1]] in prose.\n",
        ["src/A.cs"] = "class A\n{\n    // [[a/D1]]\n    const int X = 1; // [[a/D2]]\n}\n",
    };

    [Fact]
    public void Arm_a_has_no_docs_no_docket_and_no_citations()
    {
        var files = Arms.Prepare(Fixture, Arm.A, "hi");

        files.Keys.Should().BeEquivalentTo(["src/A.cs", "AGENTS.md"]);
        files["src/A.cs"].Should().Be("class A\n{\n    const int X = 1;\n}\n");
        files["AGENTS.md"].Should().Be("hi");
    }

    [Fact]
    public void Arm_b_keeps_the_docs_unchanged()
    {
        var files = Arms.Prepare(Fixture, Arm.B, "hi");

        files.Keys.Should().BeEquivalentTo(["docs/adr/0001-a.md", "src/A.cs", "AGENTS.md"]);
        files["docs/adr/0001-a.md"].Should().Be(Fixture["docs/adr/0001-a.md"]);
        files["src/A.cs"].Should().NotContain("[[");
    }

    [Theory]
    [InlineData(Arm.C)]
    [InlineData(Arm.D)]
    public void Arms_c_and_d_are_the_fixture_as_authored(Arm arm) =>
        Arms.Prepare(Fixture, arm, "hi").Should().BeEquivalentTo(new Dictionary<string, string>(Fixture) { ["AGENTS.md"] = "hi" });

    [Theory]
    [InlineData("a\r\n// [[x/D1]]\r\nb\r\n", "a\r\nb\r\n")]
    [InlineData("a // [[x/D1]] [[y/D2]]\nb", "a\nb")]
    [InlineData("// [[x/D1]]", "")]
    [InlineData("var s = \"[[not a comment]]\";\n", "var s = \"[[not a comment]]\";\n")]
    [InlineData("// see [[x/D1]] for why\n", "// see [[x/D1]] for why\n")]
    public void Strip_removes_only_citation_comments(string text, string expected) => Arms.StripCitations(text).Should().Be(expected);
}
