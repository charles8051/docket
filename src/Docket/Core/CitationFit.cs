using System.Text.RegularExpressions;

namespace Docket.Core;

/// <summary>
/// Whether each citation names the decision its code is closest to. The shell embeds every live decision and the code
/// around every citation; this ranks the cited decision against the others by cosine similarity. A citation whose code
/// sits closer to a sibling decision in the same doc than to the one it names is a candidate mis-citation. Ranks, not
/// absolute scores, carry the signal: prose and code embed apart, so even a right citation can score low. Pure.
/// </summary>
public static partial class CitationFit
{
    /// <summary>A live decision and the text that is embedded for it.</summary>
    public sealed record Candidate(DecisionNode Decision, string DocPath, string Text);

    /// <summary>A citation of a live decision and the code that is embedded for it.</summary>
    /// <param name="CoCited">The other decisions cited inside the same snippet. They share its text, so none of them
    /// can show that the citation is wrong, and none is ranked against it.</param>
    public sealed record Site(Citation Citation, string Snippet, IReadOnlySet<string>? CoCited = null);

    /// <param name="RankInDoc">1 when the cited decision is the closest of its doc's live decisions that are not co-cited.</param>
    /// <param name="BestSibling">The closest other live decision in the cited doc, or null when it has none.</param>
    /// <param name="RankOverall">The cited decision's rank among every live decision in the repository.</param>
    public sealed record Fit(
        Citation Citation,
        Candidate Cited,
        double CitedScore,
        int RankInDoc,
        int DocSize,
        Candidate? BestSibling,
        double BestSiblingScore,
        int RankOverall,
        Candidate BestOverall,
        double BestOverallScore
    )
    {
        /// <summary>How far the closest sibling beats the cited decision. Positive means the sibling is closer.</summary>
        public double Margin => BestSibling is null ? double.NegativeInfinity : BestSiblingScore - CitedScore;
    }

    /// <summary>Lines of code embedded before and after the cited line.</summary>
    public const int Before = 3;

    public const int After = 30;

    /// <summary>Characters of decision text embedded. A small embedder's context is short; the heading and the start of
    /// the body carry most of a decision's topic.</summary>
    public const int MaxDecisionChars = 3000;

    public static IReadOnlyList<Candidate> Candidates(DocGraph graph, Func<string, string> read)
    {
        var docs = graph.Docs.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var result = new List<Candidate>();
        foreach (var group in graph.Decisions.Where(d => d.SupersededBy is null).GroupBy(d => d.DocId, StringComparer.Ordinal))
        {
            if (!docs.TryGetValue(group.Key, out var doc))
                continue;
            var text = read(doc.Path);
            var lines = SplitLines(text);
            var headings = DocParser.Parse(new SourceDoc(doc.Path, text)).Decisions;
            foreach (var decision in group)
            {
                if (headings.FirstOrDefault(h => h.Number == decision.Number) is not { } heading)
                    continue;
                var body = Audit.DecisionText(lines, heading.Line);
                result.Add(new Candidate(decision, doc.Path, body.Length <= MaxDecisionChars ? body : body[..MaxDecisionChars]));
            }
        }

        return result;
    }

    /// <summary>One site per citation of a candidate. Citation markers are removed from the snippet, so the id it
    /// names cannot make it look like its target.</summary>
    public static IReadOnlyList<Site> Sites(IEnumerable<Citation> citations, IReadOnlyCollection<Candidate> candidates, Func<string, string> read)
    {
        var live = candidates.Select(c => c.Decision.Id).ToHashSet(StringComparer.Ordinal);
        var all = citations.ToList();
        var byPath = all.ToLookup(c => c.Path, StringComparer.Ordinal);
        var files = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var sites = new List<Site>();
        foreach (var c in all.Where(c => live.Contains(c.Target)))
        {
            if (!files.TryGetValue(c.Path, out var lines))
            {
                lines = SplitLines(read(c.Path));
                files[c.Path] = lines;
            }

            var coCited = byPath[c.Path]
                .Where(o => o.Line >= c.Line - Before && o.Line <= c.Line + After && o.Target != c.Target)
                .Select(o => o.Target)
                .ToHashSet(StringComparer.Ordinal);
            sites.Add(new Site(c, Snippet(lines, c.Line), coCited));
        }

        return sites;
    }

    public static string Snippet(IReadOnlyList<string> lines, int line)
    {
        var from = Math.Max(1, line - Before);
        var to = Math.Min(lines.Count, line + After);
        var text = string.Join('\n', Enumerable.Range(from, Math.Max(0, to - from + 1)).Select(n => lines[n - 1]));
        return Bracketed().Replace(text, "").Trim();
    }

    /// <summary>Scores each site against every candidate. <paramref name="siteVectors"/> and
    /// <paramref name="candidateVectors"/> are parallel to <paramref name="sites"/> and <paramref name="candidates"/>.</summary>
    public static IReadOnlyList<Fit> Score(
        IReadOnlyList<Site> sites,
        IReadOnlyList<float[]> siteVectors,
        IReadOnlyList<Candidate> candidates,
        IReadOnlyList<float[]> candidateVectors)
    {
        if (sites.Count != siteVectors.Count || candidates.Count != candidateVectors.Count)
            throw new ArgumentException("each site and candidate needs exactly one vector");

        var index = candidates.Select((c, i) => (c.Decision.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.Ordinal);
        var fits = new List<Fit>();
        for (var s = 0; s < sites.Count; s++)
        {
            if (!index.TryGetValue(sites[s].Citation.Target, out var cited))
                continue;
            var scores = candidateVectors.Select(v => Cosine(siteVectors[s], v)).ToArray();
            var citedScore = scores[cited];
            var docId = candidates[cited].Decision.DocId;
            var coCited = sites[s].CoCited ?? new HashSet<string>();
            var siblings = Enumerable.Range(0, candidates.Count)
                .Where(i => candidates[i].Decision.DocId == docId && (i == cited || !coCited.Contains(candidates[i].Decision.Id)))
                .ToList();
            var others = siblings.Where(i => i != cited).OrderByDescending(i => scores[i]).ToList();
            var best = Enumerable.Range(0, candidates.Count).MaxBy(i => scores[i]);
            fits.Add(new Fit(
                sites[s].Citation,
                candidates[cited],
                citedScore,
                1 + others.Count(i => scores[i] > citedScore),
                siblings.Count,
                others.Count > 0 ? candidates[others[0]] : null,
                others.Count > 0 ? scores[others[0]] : 0,
                1 + scores.Count(x => x > citedScore),
                candidates[best],
                scores[best]));
        }

        return fits;
    }

    public static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length)
            throw new ArgumentException("vectors differ in length");
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * (double)b[i];
            na += a[i] * (double)a[i];
            nb += b[i] * (double)b[i];
        }

        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }

    /// <summary>The ranking alone, without the model's answer: for a reader tuning the margin.</summary>
    public static string Render(Fit f)
    {
        static string S(double x) => x.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        var head = $"{f.Citation.Path}:{f.Citation.Line}: cites {f.Cited.Decision.Id} ({S(f.CitedScore)}, rank {f.RankInDoc} of {f.DocSize} in its doc, {f.RankOverall} overall)";
        var cited = $"\n    cited:   \"{f.Cited.Decision.Title}\"";
        var sibling = f.BestSibling is null ? "" : $"\n    closer:  {f.BestSibling.Decision.Id} ({S(f.BestSiblingScore)}) \"{f.BestSibling.Decision.Title}\"";
        return head + cited + sibling;
    }

    /// <summary>One line for a flagged citation, without a model's answer: the decision cited, the sibling the code sits
    /// closer to, and how much closer.</summary>
    public static string RenderFlag(Fit f) =>
        f.BestSibling is null
            ? $"{f.Citation.Path}:{f.Citation.Line}: cites {f.Cited.Decision.Id}"
            : string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{f.Citation.Path}:{f.Citation.Line}: CLOSER (+{f.Margin:0.000}) {f.Cited.Decision.Id} -> {f.BestSibling.Decision.Id} \"{f.BestSibling.Decision.Title}\"");

    private static string[] SplitLines(string text) =>
        (text.StartsWith('﻿') ? text[1..] : text).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');

    [GeneratedRegex(@"\[\[[^\[\]\r\n]+\]\]", RegexOptions.CultureInvariant)]
    private static partial Regex Bracketed();
}
