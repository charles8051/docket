using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Every identity survives the baseline file, and so do the comments that explain an entry. Pure.</summary>
public sealed class BaselineFidelityTests
{
    private static Diagnostic Finding(string subject) => new("DK003", Severity.Error, "a.md", 1, subject, "m");

    [Theory]
    [InlineData("nope ")]
    [InlineData(" nope")]
    [InlineData("no\npe")]
    [InlineData("no\r\npe")]
    [InlineData("tab\there")]
    [InlineData("\u0085next-line")]
    [InlineData(" nbsp ")]
    [InlineData("#hash")]
    [InlineData("a::b")]
    [InlineData("café \U0001F600")]
    public void An_identity_round_trips_through_the_baseline_file(string subject)
    {
        var id = Finding(subject).Identity;
        Baseline.Parse(Baseline.Render([id])).Should().Equal(id);
    }

    [Fact]
    public void Every_single_character_subject_round_trips()
    {
        for (var c = 0; c < 0x3000; c++)
        {
            var id = Finding($"x{(char)c}").Identity;
            Baseline.Parse(Baseline.Render([id])).Should().Equal([id], $"U+{c:X4}");
        }
    }

    [Fact]
    public void A_subject_that_needs_no_escaping_keeps_its_identity() =>
        Finding("docs/b.md#some-heading").Identity.Should().Be("DK003::a.md::docs/b.md#some-heading");

    [Fact]
    public void A_control_character_is_written_as_an_escape() =>
        Finding("a\nb").Identity.Should().Be(@"DK003::a.md::a\u000Ab");

    [Fact]
    public void Subjects_that_differ_only_in_surrounding_whitespace_keep_distinct_identities()
    {
        string[] ids = [Finding("x").Identity, Finding(" x").Identity, Finding("x ").Identity, Finding("x  ").Identity];
        ids.Should().OnlyHaveUniqueItems();
        Finding("x ").Identity.Should().Be("DK003::a.md::x" + (char)92 + "u0020");
        Finding(" x").Identity.Should().Be("DK003::a.md:: x");
    }

    [Fact]
    public void A_control_character_in_the_path_round_trips()
    {
        var id = new Diagnostic("DK020", Severity.Error, "docs/a\nb.md", 1, "x", "m").Identity;
        id.Should().Be(@"DK020::docs/a\u000Ab.md::x");
        Baseline.Parse(Baseline.Render([id])).Should().Equal(id);
    }

    [Fact]
    public void A_comment_above_an_entry_stays_with_it_and_goes_when_it_is_fixed()
    {
        var previous = Baseline.Render(["DK020::a.md::x", "DK020::b.md::y"])
            .Replace("DK020::a.md::x\n", "# a: the target ships later\nDK020::a.md::x\n", StringComparison.Ordinal)
            .Replace("DK020::b.md::y\n", "# b: fixed soon\nDK020::b.md::y\n", StringComparison.Ordinal);

        var next = Baseline.Rewrite(previous, ["DK020::c.md::z", "DK020::a.md::x"]);

        next.Should().Contain("# a: the target ships later\nDK020::a.md::x\nDK020::c.md::z\n");
        next.Should().NotContain("fixed soon");
        Baseline.Parse(next).Should().Equal("DK020::a.md::x", "DK020::c.md::z");
    }

    [Fact]
    public void A_file_comment_set_off_by_a_blank_line_stays_at_the_top_and_the_header_is_not_repeated()
    {
        var previous = Baseline.Render([]) + "# owned by the docs team\n\n# why x\nDK020::a.md::x\n";

        var next = Baseline.Rewrite(previous, ["DK020::a.md::x"]);

        next.Should().Be(Baseline.Render([]) + "# owned by the docs team\n\n# why x\nDK020::a.md::x\n");
        Baseline.Rewrite(next, ["DK020::a.md::x"]).Should().Be(next);
    }

    [Fact]
    public void Each_copy_of_a_repeated_entry_keeps_its_own_comment()
    {
        var previous = "# first\nDK020::a.md::x\n# second\nDK020::a.md::x\n";
        Baseline.Rewrite(previous, ["DK020::a.md::x", "DK020::a.md::x"])
            .Should().EndWith("# first\nDK020::a.md::x\n# second\nDK020::a.md::x\n");
    }

    [Fact]
    public void A_comment_with_crlf_line_endings_is_kept() =>
        Baseline.Rewrite("# why\r\nDK020::a.md::x\r\n", ["DK020::a.md::x"]).Should().EndWith("# why\nDK020::a.md::x\n");
}
