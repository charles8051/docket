using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Ranking a cited decision against its siblings, given vectors. Pure: the vectors are made by hand.</summary>
public sealed class CitationFitTests
{
    private const string Adr = """
        ---
        id: pay-adr
        type: adr
        ---
        # Payments

        ## Decision 1: Retry
        Retry three times.

        ## Decision 2: Old
        Superseded-by: [[pay-adr/D3]]

        ## Decision 3: Jitter
        Add jitter.
        """;

    private const string Other = """
        ---
        id: log-adr
        type: adr
        ---
        # Logging

        ## Decision 1: Structured
        Log as JSON.
        """;

    private const string Code = "a\n// [[pay-adr/D1]] retry\nRetry(3);\n// [[pay-adr/D2]]\n// [[log-adr/D1]]\n";

    private static (IReadOnlyList<CitationFit.Candidate> Candidates, IReadOnlyList<CitationFit.Site> Sites) Build()
    {
        var files = new Dictionary<string, string> { ["docs/pay.md"] = Adr, ["docs/log.md"] = Other, ["src/a.cs"] = Code };
        var graph = DocketRun.Check(files.Keys.ToList(), p => files[p], new CheckOptions(Citations: ["src/"]));
        var candidates = CitationFit.Candidates(graph, p => files[p]);
        return (candidates, CitationFit.Sites(graph.Citations, candidates, p => files[p]));
    }

    [Fact]
    public void Superseded_decisions_are_neither_candidates_nor_sites()
    {
        var (candidates, sites) = Build();
        candidates.Select(c => c.Decision.Id).Should().BeEquivalentTo(["pay-adr/D1", "pay-adr/D3", "log-adr/D1"]);
        sites.Select(s => s.Citation.Target).Should().Equal("pay-adr/D1", "log-adr/D1");
    }

    [Fact]
    public void Snippets_drop_citation_markers() =>
        Build().Sites[0].Snippet.Should().NotContain("[[").And.Contain("Retry(3);");

    [Fact]
    public void A_sibling_closer_than_the_cited_decision_ranks_it_second()
    {
        var (candidates, sites) = Build();
        // The pay-adr/D1 citation's code points at D3's vector.
        float[] Vec(string id) => id switch { "pay-adr/D1" => [1, 0, 0], "pay-adr/D3" => [0, 1, 0], _ => [0, 0, 1] };
        var siteVectors = sites.Select(s => s.Citation.Target == "pay-adr/D1" ? new float[] { 0.2f, 1, 0 } : new float[] { 0, 0, 1 }).ToList();
        var fits = CitationFit.Score(sites, siteVectors, candidates, candidates.Select(c => Vec(c.Decision.Id)).ToList());

        var pay = fits.Single(f => f.Cited.Decision.Id == "pay-adr/D1");
        pay.RankInDoc.Should().Be(2);
        pay.DocSize.Should().Be(2);
        pay.BestSibling!.Decision.Id.Should().Be("pay-adr/D3");
        pay.Margin.Should().BeGreaterThan(0);

        var log = fits.Single(f => f.Cited.Decision.Id == "log-adr/D1");
        log.RankInDoc.Should().Be(1);
        log.BestSibling.Should().BeNull();
        log.RankOverall.Should().Be(1);
    }

    [Fact]
    public void A_flag_names_the_cited_decision_the_closer_sibling_and_the_margin()
    {
        var (candidates, sites) = Build();
        float[] Vec(string id) => id switch { "pay-adr/D1" => [1, 0, 0], "pay-adr/D3" => [0, 1, 0], _ => [0, 0, 1] };
        var siteVectors = sites.Select(s => s.Citation.Target == "pay-adr/D1" ? new float[] { 0.2f, 1, 0 } : new float[] { 0, 0, 1 }).ToList();
        var pay = CitationFit.Score(sites, siteVectors, candidates, candidates.Select(c => Vec(c.Decision.Id)).ToList())
            .Single(f => f.Cited.Decision.Id == "pay-adr/D1");
        CitationFit.RenderFlag(pay).Should().MatchRegex(@"^src/a\.cs:2: CLOSER \(\+0\.\d{3}\) pay-adr/D1 -> pay-adr/D3 ""Decision 3: Jitter""$");
    }

    [Fact]
    public void A_decision_cited_in_the_same_snippet_is_not_ranked_against_it()
    {
        var (candidates, _) = Build();
        var site = new CitationFit.Site(new Citation("src/a.cs", 2, "pay-adr/D1"), "x", new HashSet<string> { "pay-adr/D3" });
        float[] Vec(string id) => id == "pay-adr/D3" ? [0, 1, 0] : [1, 0, 0];
        var fit = CitationFit.Score([site], [[0.2f, 1, 0]], candidates, candidates.Select(c => Vec(c.Decision.Id)).ToList()).Single();
        fit.RankInDoc.Should().Be(1);
        fit.BestSibling.Should().BeNull();
    }

    [Fact]
    public void Sites_record_the_decisions_cited_beside_them()
    {
        var (_, sites) = Build();
        sites.Single(s => s.Citation.Target == "pay-adr/D1").CoCited.Should().BeEquivalentTo(["pay-adr/D2", "log-adr/D1"]);
    }

    [Fact]
    public void Cosine_is_bounded_and_symmetric() =>
        Gen.Single[-10, 10].Array[3].Select(Gen.Single[-10, 10].Array[3]).Sample((a, b) =>
        {
            var ab = CitationFit.Cosine(a, b);
            return ab >= -1 - 1e-9 && ab <= 1 + 1e-9 && Math.Abs(ab - CitationFit.Cosine(b, a)) < 1e-12;
        });
}
