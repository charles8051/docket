using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>A fenced code block that never closes is reported at its opening line. Pure.</summary>
public sealed class FenceTests
{
    private static DocGraph Run(string aBody, string bBody = "")
    {
        var docs = new Dictionary<string, string>
        {
            ["a.md"] = $"---\nid: a\ntype: guide\n---\n\n# A\n\n{aBody}",
            ["b.md"] = $"---\nid: b\ntype: guide\n---\n\n{bBody}\n",
        };
        return DocketRun.Check(docs.Keys.ToList(), p => docs[p], new CheckOptions());
    }

    [Fact]
    public void A_closing_line_with_text_after_the_fence_leaves_the_block_open_to_the_end_of_the_file()
    {
        var graph = Run("```\ncode\n``` some text after the fence\n\n## Later\n", "See [later](a.md#later).");

        var fence = graph.Diagnostics.Should().ContainSingle(d => d.Code == "DK024").Which;
        fence.Path.Should().Be("a.md");
        fence.Line.Should().Be(8);
        fence.Severity.Should().Be(Severity.Warning);
        graph.Diagnostics.Should().Contain(d => d.Code == "DK021" && d.Path == "b.md");
    }

    [Fact]
    public void A_fence_open_at_the_end_of_the_file_is_reported()
    {
        var graph = Run("~~~csharp\nvar x = 1;\n");
        graph.Diagnostics.Should().ContainSingle().Which.Subject.Should().Be("~~~csharp");
    }

    [Theory]
    [InlineData("```\ncode\n```\n\n## Later\n")]
    [InlineData("````\n```\nnested\n```\n````\n")]
    [InlineData("> ```\n> quoted\n\nafter the quote\n")]
    [InlineData("- item\n\n  ```\n  code\n\nafter the list\n")]
    public void A_closed_fence_or_one_its_container_ends_is_not_reported(string body)
    {
        Run(body).Diagnostics.Should().NotContain(d => d.Code == "DK024");
    }
}
