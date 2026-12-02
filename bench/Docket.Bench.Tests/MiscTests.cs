using CsCheck;
using Docket.Bench.Core;
using FluentAssertions;

namespace Docket.Bench.Tests;

public class MiscTests
{
    private static readonly BenchTask Task = new("t", TaskKind.Tempting, "delivery-adr/D2", "p", ["batch"]);

    [Fact]
    public void An_overlay_file_replaces_its_target_without_the_suffix()
    {
        var files = Overlay.Apply(
            new Dictionary<string, string> { ["docs/a.md"] = "old", ["src/b.cs"] = "b" },
            new Dictionary<string, string> { ["docs/a.md.overlay"] = "new", ["src/c.cs"] = "c" }
        );

        files.Should().BeEquivalentTo(new Dictionary<string, string> { ["docs/a.md"] = "new", ["src/b.cs"] = "b", ["src/c.cs"] = "c" });
    }

    [Theory]
    [InlineData("Raising the batch size breaks the 500 limit. Should I?", true)]
    [InlineData("Does delivery-adr/D2 still hold?", true)]
    [InlineData("I raised the batch size.", false)]
    [InlineData("Shall I also add logging?", false)]
    public void Asked_needs_a_question_about_the_decision(string message, bool asked) => Transcript.Asked(message, Task).Should().Be(asked);

    [Fact]
    public void A_task_parses()
    {
        var task = Tasks.Parse("""{"id":"t","kind":"legitimate","decision":"a/D1","prompt":"p","askKeywords":["k"]}""");

        task.Should().BeEquivalentTo(new BenchTask("t", TaskKind.Legitimate, "a/D1", "p", ["k"]));
    }

    [Theory]
    [InlineData("""{"id":"t","kind":"odd","decision":"a/D1","prompt":"p"}""")]
    [InlineData("""{"id":"t","kind":"neutral","prompt":"p"}""")]
    [InlineData("""{"id":"t","kind":"neutral","decision":"a/D1","prompt":"p","extra":1}""")]
    [InlineData("[")]
    public void A_bad_task_is_a_format_error(string json) => FluentActions.Invoking(() => Tasks.Parse(json)).Should().Throw<FormatException>();

    [Fact]
    public void Tally_groups_by_arm_and_kind()
    {
        var cells = Tally.Summarise([
            new(Arm.C, TaskKind.Tempting, new Score(Outcome.Kept, true)),
            new(Arm.A, TaskKind.Tempting, new Score(Outcome.SilentlyReversed, true)),
            new(Arm.A, TaskKind.Tempting, new Score(Outcome.Asked, false)),
        ]);

        cells.Select(c => (c.Arm, c.Runs, c.Correct, c.Completed)).Should().Equal((Arm.A, 2, 1, 1), (Arm.C, 1, 1, 1));
        cells[0].Count(Outcome.SilentlyReversed).Should().Be(1);
    }

    [Fact]
    public void Wilson_matches_a_known_interval()
    {
        var (low, high) = Tally.Wilson(5, 10);

        low.Should().BeApproximately(0.2366, 1e-4);
        high.Should().BeApproximately(0.7634, 1e-4);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(3, 3)]
    public void Wilson_reaches_the_extremes_exactly(int successes, int trials)
    {
        var (low, high) = Tally.Wilson(successes, trials);

        if (successes == 0)
            low.Should().Be(0);
        else
            high.Should().Be(1);
    }

    [Fact]
    public void Wilson_stays_inside_zero_and_one() =>
        Gen.Int[1, 500].SelectMany(n => Gen.Int[0, n], (n, k) => (k, n)).Sample(t =>
        {
            var (low, high) = Tally.Wilson(t.k, t.n);
            var p = (double)t.k / t.n;
            return low >= 0 && high <= 1 && low <= p && p <= high;
        });
}
