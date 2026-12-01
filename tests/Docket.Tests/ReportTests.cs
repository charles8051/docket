using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Which printed errors are new, and how a new one is annotated. Pure.</summary>
public sealed class ReportTests
{
    private static Diagnostic Error(string path, string subject) => new("DK020", Severity.Error, path, 3, subject, "m");

    [Fact]
    public void A_known_error_is_marked_known_and_a_new_one_is_not()
    {
        var lines = Report.Classify([Error("a.md", "x"), Error("b.md", "y")], ["DK020::a.md::x"]);
        lines.Select(l => l.Known).Should().Equal(true, false);
    }

    [Fact]
    public void Per_identity_only_as_many_copies_as_are_known_are_known()
    {
        var lines = Report.Classify([Error("a.md", "x"), Error("a.md", "x")], ["DK020::a.md::x"]);
        lines.Select(l => l.Known).Should().Equal(true, false);
    }

    [Fact]
    public void A_warning_is_never_known()
    {
        var warning = new Diagnostic("DK020", Severity.Warning, "a.md", 1, "x", "m");
        Report.Classify([warning], ["DK020::a.md::x"]).Single().Known.Should().BeFalse();
    }

    [Fact]
    public void The_new_errors_are_the_ones_the_gate_fails_on()
    {
        IReadOnlyList<Diagnostic> found = [Error("a.md", "x"), Error("a.md", "x"), Error("b.md", "y"), Error("c.md", "z")];
        IReadOnlyList<string> known = ["DK020::a.md::x", "DK020::c.md::z", "DK020::d.md::w"];

        var fresh = Report.Classify(found, known).Where(l => !l.Known).Select(l => l.Diagnostic.Identity).Order(StringComparer.Ordinal);
        fresh.Should().Equal(Gate.Decide(found.Select(d => d.Identity).ToList(), known).New);
    }

    [Fact]
    public void An_annotation_escapes_its_properties_and_message()
    {
        var d = new Diagnostic("DK021", Severity.Error, "a.md", 7, "x", "50% of\nit");
        Report.Annotation(d, "docs/a,b:c.md").Should().Be("::error file=docs/a%2Cb%3Ac.md,line=7,title=DK021::50%25 of%0Ait");
    }
}
