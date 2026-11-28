using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Which errors fail a check: only those neither the base revision nor the baseline knows. Pure.</summary>
public sealed class GateTests
{
    [Fact]
    public void Errors_the_base_already_has_do_not_fail_a_change()
    {
        var verdict = Gate.Decide(["DK020::a.md::x", "DK020::b.md::y"], Gate.Known(["DK020::a.md::x", "DK020::b.md::y"], null));
        verdict.Passes.Should().BeTrue();
        verdict.Known.Should().Be(2);
    }

    [Fact]
    public void An_error_the_change_introduces_fails_it()
    {
        var verdict = Gate.Decide(["DK020::a.md::x", "DK020::c.md::z"], Gate.Known(["DK020::a.md::x"], null));
        verdict.Passes.Should().BeFalse();
        verdict.New.Should().Equal("DK020::c.md::z");
    }

    [Fact]
    public void A_second_copy_of_a_known_error_is_new() =>
        Gate.Decide(["DK020::a.md::x", "DK020::a.md::x"], Gate.Known(["DK020::a.md::x"], null)).New.Should().Equal("DK020::a.md::x");

    [Fact]
    public void A_gone_error_is_reported_and_never_fails()
    {
        var verdict = Gate.Decide([], Gate.Known(null, ["DK020::a.md::x"]));
        verdict.Passes.Should().BeTrue();
        verdict.Gone.Should().Equal("DK020::a.md::x");
    }

    [Fact]
    public void A_baseline_mismerged_to_one_copy_too_many_stays_green()
    {
        // Two branches each fixed one of four copies; git merged both to three. Two remain.
        var verdict = Gate.Decide(Enumerable.Repeat("DK020::a.md::x", 2).ToList(), Gate.Known(null, Enumerable.Repeat("DK020::a.md::x", 3).ToList()));
        verdict.Passes.Should().BeTrue();
        verdict.Gone.Should().HaveCount(1);
    }

    [Fact]
    public void A_change_can_record_an_error_it_adds_in_the_baseline() =>
        Gate.Decide(["DK020::a.md::x", "DK020::t.md::placeholder"], Gate.Known(["DK020::a.md::x"], ["DK020::t.md::placeholder"]))
            .Passes.Should().BeTrue();

    [Fact]
    public void Known_takes_the_higher_count_per_identity_not_the_sum() =>
        Gate.Known(["a", "a", "b"], ["a", "c", "c"]).Should().Equal("a", "a", "b", "c", "c");
}
