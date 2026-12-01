using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Which files `why` reads and which files `delta` counts as changed. Pure.</summary>
public sealed class SelectionTests
{
    private static readonly string[] Files = ["README.md", "docs/pay.md", "src/Pay/Retry.cs", "src/Pay/Log.cs", "src/Payments.cs", "tool.sh"];

    private static Why.Selection Select(bool ignoresCase = false, params string[] wanted) => Why.Select(wanted, Files, ignoresCase);

    [Fact]
    public void A_folder_names_every_source_file_under_it_and_no_doc()
    {
        Select(false, "src/Pay").Sources.Should().Equal("src/Pay/Log.cs", "src/Pay/Retry.cs");
        Select(false, ".").Sources.Should().Equal("src/Pay/Log.cs", "src/Pay/Retry.cs", "src/Payments.cs", "tool.sh");
    }

    [Fact]
    public void A_folder_does_not_match_a_file_that_only_shares_its_prefix() =>
        Select(false, "src/Pay").Sources.Should().NotContain("src/Payments.cs");

    [Fact]
    public void A_file_names_itself_and_several_paths_are_merged_in_order() =>
        Select(false, "tool.sh", "src/Pay/Retry.cs").Sources.Should().Equal("src/Pay/Retry.cs", "tool.sh");

    [Fact]
    public void A_path_that_names_no_source_file_is_reported_by_index()
    {
        var selection = Select(false, "src/Pay", "src/nope", "docs/pay.md");
        selection.Empty.Should().Equal(1, 2);
        selection.Outside.Should().BeNull();
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../other")]
    public void A_path_above_the_repository_is_outside(string path)
    {
        var selection = Select(false, "src/Pay", path);
        selection.Outside.Should().Be(path);
        selection.Sources.Should().BeEmpty();
    }

    [Fact]
    public void Case_matters_only_where_the_volume_says_it_does()
    {
        Select(false, "SRC/pay").Empty.Should().Equal(0);
        Select(true, "SRC/pay").Sources.Should().Equal("src/Pay/Log.cs", "src/Pay/Retry.cs");
        Select(true, "src/pay/retry.CS").Sources.Should().Equal("src/Pay/Retry.cs");
    }

    private static readonly Dictionary<string, string> Base = new()
    {
        ["src/same.cs"] = "a\nb\n",
        ["src/crlf.cs"] = "a\nb\n",
        ["src/edited.cs"] = "a\n",
        ["src/gone.cs"] = "a\n",
        ["vendor/edited.cs"] = "a\n",
    };

    private static readonly Dictionary<string, string> Now = new()
    {
        ["src/same.cs"] = "a\nb\n",
        ["src/crlf.cs"] = "a\r\nb\r\n",
        ["src/edited.cs"] = "a\nb\n",
        ["src/new.cs"] = "a\n",
        ["vendor/edited.cs"] = "b\n",
    };

    [Fact]
    public void A_cited_file_is_changed_when_new_or_edited_but_not_when_only_its_line_endings_differ() =>
        Delta.ChangedSources(Now.Keys, Base.Keys, p => p.StartsWith("src/", StringComparison.Ordinal), p => Now[p], p => Base[p])
            .Order(StringComparer.Ordinal)
            .Should().Equal("src/edited.cs", "src/new.cs");
}
