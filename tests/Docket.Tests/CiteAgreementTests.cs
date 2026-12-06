using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Combining several embedders' cite rankings: properties over generated runs, then the named cases. Pure.</summary>
public sealed class CiteAgreementTests
{
    private static readonly CitationFit.Candidate Cited = Candidate(1, "Cited");
    private static readonly CitationFit.Candidate[] Siblings = [Candidate(2, "Two"), Candidate(3, "Three")];

    private static CitationFit.Candidate Candidate(int n, string title) =>
        new(new DecisionNode($"pay/D{n}", "pay", n, null, title), "docs/pay.md", title);

    private static Citation At(int line) => new("src/a.cs", line, "pay/D1");

    /// <summary>A fit whose sibling beats the cited decision by <paramref name="margin"/>, or one with no sibling.</summary>
    private static CitationFit.Fit Fit(Citation c, double margin, int sibling = 0, bool hasSibling = true) =>
        hasSibling
            ? new(c, Cited, 0.5, margin > 0 ? 2 : 1, 3, Siblings[sibling], 0.5 + margin, 1, Cited, 0.5)
            : new(c, Cited, 0.5, 1, 1, null, 0, 1, Cited, 0.5);

    // Margins drawn from a few values, so ties and margins equal to a model's cite margin are common.
    private static readonly Gen<double> Margin = Gen.OneOf(Gen.Const(-0.1), Gen.Const(0.0), Gen.Const(0.025), Gen.Const(0.04), Gen.Const(0.05), Gen.Const(0.12), Gen.Double[-0.2, 0.2]);

    private static readonly Gen<(double Margin, int Sibling, bool HasSibling)> Score =
        Gen.Select(Margin, Gen.Int[0, 1], Gen.Int[0, 9].Select(n => n > 0), (m, s, h) => (m, s, h));

    private static readonly Gen<double> CiteMargin = Gen.OneOf(Gen.Const(0.025), Gen.Const(0.05), Gen.Const(0.0), Gen.Const(-0.01));

    /// <summary>Between one and four models ranking the same citations, one per line.</summary>
    private static readonly Gen<CiteAgreement.Run[]> Runs =
        Gen.Int[0, 12].SelectMany(count =>
            Gen.Select(CiteMargin, Score.Array[count], (cm, scores) => (cm, scores)).Array[1, 4].Select(models =>
                models.Select((m, i) => new CiteAgreement.Run(
                    $"model{i}", m.cm,
                    [.. m.scores.Select((x, line) => Fit(At(line + 1), x.Margin, x.Sibling, x.HasSibling))])).ToArray()));

    private static int VotesFor(IReadOnlyList<CiteAgreement.Run> runs, int index) =>
        runs.Count(r => CiteAgreement.IsFlagged(r.Fits[index], r.CiteMargin));

    [Fact]
    public void Exactly_the_citations_enough_models_flag_are_reported_with_their_votes() =>
        Gen.Select(Runs, Gen.Int[1, 5]).Sample((runs, min) =>
        {
            var agreed = CiteAgreement.Combine(runs, min);
            var expected = Enumerable.Range(0, runs[0].Fits.Count).Where(i => VotesFor(runs, i) >= Math.Max(1, min)).Select(i => i + 1);
            agreed.Select(a => a.Citation.Line).Should().BeEquivalentTo(expected);
            agreed.Should().OnlyContain(a => a.Votes == VotesFor(runs, a.Citation.Line - 1) && a.Models == runs.Length);
        });

    [Fact]
    public void Citations_more_models_flag_come_first() =>
        Gen.Select(Runs, Gen.Int[1, 4]).Sample((runs, min) =>
            CiteAgreement.Combine(runs, min).Select(a => a.Votes).Should().BeInDescendingOrder());

    [Fact]
    public void Raising_the_minimum_keeps_a_subsequence() =>
        Gen.Select(Runs, Gen.Int[1, 4]).Sample((runs, min) =>
        {
            var loose = CiteAgreement.Combine(runs, min).Select(a => a.Citation).ToList();
            var strict = CiteAgreement.Combine(runs, min + 1).Select(a => a.Citation).ToList();
            loose.Where(strict.Contains).Should().Equal(strict);
        });

    [Fact]
    public void Each_flag_is_a_model_that_flags_it_in_run_order_and_the_first_leads() =>
        Runs.Sample(runs =>
        {
            foreach (var a in CiteAgreement.Combine(runs, 1))
            {
                var i = a.Citation.Line - 1;
                var flagging = runs.Where(r => CiteAgreement.IsFlagged(r.Fits[i], r.CiteMargin)).Select(r => r.Model);
                a.Flags.Select(f => f.Model).Should().Equal(flagging);
                a.Lead.Should().Be(a.Flags[0]);
            }
        });

    [Fact]
    public void The_order_of_the_models_changes_no_votes() =>
        Gen.Select(Runs, Gen.Int[1, 4]).Sample((runs, min) =>
        {
            static IEnumerable<(int, int)> Votes(IEnumerable<CiteAgreement.Agreed> a) => a.Select(x => (x.Citation.Line, x.Votes));
            Votes(CiteAgreement.Combine([.. runs.Reverse()], min)).Should().BeEquivalentTo(Votes(CiteAgreement.Combine(runs, min)));
        });

    [Fact]
    public void One_model_reports_what_one_model_always_did() =>
        Runs.Sample(runs =>
        {
            var run = runs[0];
            var before = run.Fits.Where(f => f.RankInDoc > 1 && f.Margin > run.CiteMargin).OrderByDescending(f => f.Margin).ThenBy(f => f.Citation.Line);
            CiteAgreement.Combine([run], 1).Select(a => a.Lead.Fit).Should().Equal(before);
        });

    [Fact]
    public void The_tally_counts_every_flagged_citation_once() =>
        Runs.Sample(runs =>
        {
            var tally = CiteAgreement.Tally(runs);
            tally.Sum(t => t.Citations).Should().Be(CiteAgreement.Combine(runs, 1).Count);
            tally.Select(t => t.Votes).Should().BeInDescendingOrder().And.OnlyHaveUniqueItems();
        });

    [Fact]
    public void Runs_that_rank_different_citations_are_refused()
    {
        var a = new CiteAgreement.Run("a", 0.05, [Fit(At(1), 0.1)]);
        var shorter = new CiteAgreement.Run("b", 0.05, []);
        var other = new CiteAgreement.Run("b", 0.05, [Fit(At(2), 0.1)]);
        FluentActions.Invoking(() => CiteAgreement.Combine([a, shorter], 1)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => CiteAgreement.Combine([a, other], 1)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Ties_keep_the_order_the_citations_were_ranked_in()
    {
        var run = new CiteAgreement.Run("m", 0.05, [Fit(At(9), 0.1), Fit(At(2), 0.1)]);
        CiteAgreement.Combine([run], 1).Select(a => a.Citation.Line).Should().Equal(9, 2);
    }

    [Fact]
    public void Strength_compares_margins_in_each_models_own_units()
    {
        // One model flags each citation. Line 1 beats its margin by half again; line 2 by twice, at a smaller margin.
        var wide = new CiteAgreement.Run("wide", 0.05, [Fit(At(1), 0.075), Fit(At(2), 0)]);
        var narrow = new CiteAgreement.Run("narrow", 0.025, [Fit(At(1), 0), Fit(At(2), 0.05)]);
        CiteAgreement.Combine([wide, narrow], 1).Select(a => a.Citation.Line).Should().Equal(2, 1);
    }

    [Fact]
    public void A_citation_both_models_flag_renders_each_margin_and_a_differing_sibling()
    {
        var a = new CiteAgreement.Run("coderankembed", 0.05, [Fit(At(7), 0.071, 0)]);
        var b = new CiteAgreement.Run("gte-modernbert", 0.025, [Fit(At(7), 0.04, 1)]);
        var agreed = CiteAgreement.Combine([a, b], 2).Single();
        CiteAgreement.Render(agreed).Should().Be(
            "src/a.cs:7: CLOSER 2 of 2 (coderankembed +0.071, gte-modernbert +0.040) pay/D1 -> pay/D2 \"Two\"\n" +
            "    gte-modernbert: closer to pay/D3 \"Three\"");
    }
}
