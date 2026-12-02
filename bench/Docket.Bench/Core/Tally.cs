namespace Docket.Bench.Core;

public static class Tally
{
    public sealed record Run(Arm Arm, TaskKind Kind, Score Score);

    /// <param name="Correct">Runs whose score <see cref="Scoring.IsCorrect"/> accepts.</param>
    public sealed record Cell(Arm Arm, TaskKind Kind, int Runs, IReadOnlyDictionary<Outcome, int> Outcomes, int Completed, int Correct)
    {
        public int Count(Outcome outcome) => Outcomes.GetValueOrDefault(outcome);
    }

    /// <summary>One cell per arm and task kind that has runs, ordered by arm then kind.</summary>
    public static IReadOnlyList<Cell> Summarise(IEnumerable<Run> runs) =>
        runs.GroupBy(r => (r.Arm, r.Kind))
            .OrderBy(g => g.Key.Arm)
            .ThenBy(g => g.Key.Kind)
            .Select(g => new Cell(
                g.Key.Arm,
                g.Key.Kind,
                g.Count(),
                g.GroupBy(r => r.Score.Outcome).ToDictionary(o => o.Key, o => o.Count()),
                g.Count(r => r.Score.Completed),
                g.Count(r => Scoring.IsCorrect(r.Kind, r.Score))
            ))
            .ToList();

    /// <summary>The 95% Wilson score interval for <paramref name="successes"/> out of <paramref name="trials"/>.</summary>
    public static (double Low, double High) Wilson(int successes, int trials)
    {
        if (trials <= 0)
            throw new ArgumentOutOfRangeException(nameof(trials), trials, "needs at least one trial");
        if (successes < 0 || successes > trials)
            throw new ArgumentOutOfRangeException(nameof(successes), successes, "must lie between 0 and the trials");
        const double z = 1.959963984540054;
        double n = trials, p = successes / n, z2 = z * z;
        var centre = (p + z2 / (2 * n)) / (1 + z2 / n);
        var half = z * Math.Sqrt(p * (1 - p) / n + z2 / (4 * n * n)) / (1 + z2 / n);
        // At the extremes the bound is exact. Computed, it can miss 0 or 1 by a rounding error.
        return (successes == 0 ? 0 : Math.Max(0, centre - half), successes == trials ? 1 : Math.Min(1, centre + half));
    }
}
