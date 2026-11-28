namespace Docket.Core;

/// <summary>
/// Whether a check passes. The known errors come from the base revision (with <c>--since</c>), the baseline, or both.
/// Only an error that is not known fails the check. A known error that is gone is reported, never failed on, so a
/// stale or mismerged baseline cannot turn a branch red. Pure.
/// </summary>
public static class Gate
{
    public sealed record Verdict(IReadOnlyList<string> New, IReadOnlyList<string> Gone, int Known)
    {
        public bool Passes => New.Count == 0;
    }

    /// <summary>
    /// The errors a check may find without failing: per identity, the higher of the base revision's count and the
    /// baseline's. So a pull request inherits its base's errors, and can still record one it means to add.
    /// </summary>
    public static IReadOnlyList<string> Known(IReadOnlyList<string>? atBase, IReadOnlyList<string>? baseline)
    {
        static Dictionary<string, int> Counts(IReadOnlyList<string>? ids) =>
            (ids ?? []).GroupBy(i => i, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var fromBase = Counts(atBase);
        var fromBaseline = Counts(baseline);
        return fromBase.Keys.Union(fromBaseline.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .SelectMany(id => Enumerable.Repeat(id, Math.Max(fromBase.GetValueOrDefault(id), fromBaseline.GetValueOrDefault(id))))
            .ToList();
    }

    /// <param name="now">The identities of the errors found now. A repeated identity counts each time.</param>
    /// <param name="known">The identities already known, as a multiset.</param>
    public static Verdict Decide(IReadOnlyList<string> now, IReadOnlyList<string> known)
    {
        var comparison = Baseline.Compare(now, known);
        return new Verdict(comparison.Added, comparison.Removed, now.Count - comparison.Added.Count);
    }
}
