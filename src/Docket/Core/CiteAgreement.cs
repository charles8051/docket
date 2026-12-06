using System.Globalization;

namespace Docket.Core;

/// <summary>
/// Combines the <c>cite</c> rankings of several embedders. Each model flags a citation when another decision in the
/// doc beats the cited one by more than that model's own margin. A citation is reported when at least a given number
/// of models flag it, and the citations most models flag come first. Models that rank alike still disagree on most of
/// their flags, and a citation several of them flag is far more often wrong than one a single model flags. Pure.
/// </summary>
public static class CiteAgreement
{
    /// <summary>One model's fits, parallel to every other run's: the same citations in the same order.</summary>
    public sealed record Run(string Model, double CiteMargin, IReadOnlyList<CitationFit.Fit> Fits);

    /// <summary>One model's flag on a citation.</summary>
    public sealed record Flag(string Model, double CiteMargin, CitationFit.Fit Fit)
    {
        /// <summary>The margin in units of the model's own cite margin, so models that spread their similarities
        /// differently can be compared. A margin of zero or less leaves the margin as it is.</summary>
        public double Strength => Fit.Margin / (CiteMargin > 0 ? CiteMargin : 1);
    }

    /// <param name="Flags">The models that flag the citation, in the order the runs were given. Never empty.</param>
    /// <param name="Models">How many models ranked the citation.</param>
    public sealed record Agreed(IReadOnlyList<Flag> Flags, int Models)
    {
        /// <summary>The first model, in run order, that flags the citation. Its sibling is the one reported and
        /// put to a hosted judge.</summary>
        public Flag Lead => Flags[0];

        public Citation Citation => Lead.Fit.Citation;

        public int Votes => Flags.Count;

        /// <summary>The mean <see cref="Flag.Strength"/> of the flags.</summary>
        public double Strength => Flags.Average(f => f.Strength);
    }

    /// <summary>Whether one model flags a fit: a sibling ranks above the cited decision by more than the margin.</summary>
    public static bool IsFlagged(CitationFit.Fit fit, double citeMargin) => fit.RankInDoc > 1 && fit.Margin > citeMargin;

    /// <summary>
    /// Every citation at least <paramref name="minVotes"/> models flag. Most votes first; then the greater mean strength;
    /// then the lead's greater margin; then by path, line and target. Throws when the runs do not rank the same
    /// citations in the same order.
    /// </summary>
    public static IReadOnlyList<Agreed> Combine(IReadOnlyList<Run> runs, int minVotes)
    {
        if (runs.Count == 0)
            return [];
        var count = runs[0].Fits.Count;
        if (runs.Any(r => r.Fits.Count != count))
            throw new ArgumentException("every run must rank the same citations");

        var agreed = new List<Agreed>();
        for (var i = 0; i < count; i++)
        {
            var citation = runs[0].Fits[i].Citation;
            if (runs.Any(r => r.Fits[i].Citation != citation))
                throw new ArgumentException("every run must rank the same citations in the same order");
            var flags = runs.Where(r => IsFlagged(r.Fits[i], r.CiteMargin)).Select(r => new Flag(r.Model, r.CiteMargin, r.Fits[i])).ToList();
            if (flags.Count > 0 && flags.Count >= minVotes)
                agreed.Add(new Agreed(flags, runs.Count));
        }

        return
        [
            .. agreed
                .OrderByDescending(a => a.Votes)
                .ThenByDescending(a => a.Strength)
                .ThenByDescending(a => a.Lead.Fit.Margin)
                .ThenBy(a => a.Citation.Path, StringComparer.Ordinal)
                .ThenBy(a => a.Citation.Line)
                .ThenBy(a => a.Citation.Target, StringComparer.Ordinal),
        ];
    }

    /// <summary>How many citations each number of models flags, most votes first: <c>(3, 2), (2, 5), (1, 40)</c>.</summary>
    public static IReadOnlyList<(int Votes, int Citations)> Tally(IReadOnlyList<Run> runs) =>
    [
        .. Combine(runs, 1).GroupBy(a => a.Votes).OrderByDescending(g => g.Key).Select(g => (g.Key, g.Count())),
    ];

    /// <summary>
    /// One line for a citation several models flag: how many of them, each one's margin, the cited decision and the
    /// lead's sibling. A model whose closer sibling differs from the lead's gets a line of its own.
    /// </summary>
    public static string Render(Agreed a)
    {
        var lead = a.Lead.Fit;
        var margins = string.Join(", ", a.Flags.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Model} +{f.Fit.Margin:0.000}")));
        var head = $"{a.Citation.Path}:{a.Citation.Line}: CLOSER {a.Votes} of {a.Models} ({margins}) {lead.Cited.Decision.Id} -> {lead.BestSibling?.Decision.Id} \"{lead.BestSibling?.Decision.Title}\"";
        var others = a.Flags.Skip(1)
            .Where(f => f.Fit.BestSibling?.Decision.Id != lead.BestSibling?.Decision.Id)
            .Select(f => $"\n    {f.Model}: closer to {f.Fit.BestSibling?.Decision.Id} \"{f.Fit.BestSibling?.Decision.Title}\"");
        return head + string.Concat(others);
    }
}
