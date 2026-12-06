using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The BPE merge of one word. Pure.</summary>
public sealed class BpeTests
{
    private static readonly Gen<List<string>> Word = Gen.Char['a', 'c'].Select(c => c.ToString()).List[0, 12];

    /// <summary>Merges over the symbols a word can reach, each with a distinct rank.</summary>
    private static readonly Gen<Dictionary<(string, string), int>> Ranks =
        Gen.Select(Gen.Char['a', 'c'], Gen.Char['a', 'c'], Gen.Int[0, 2]).List[0, 10].Select(pairs =>
        {
            var ranks = new Dictionary<(string, string), int>();
            var reachable = new List<string> { "a", "b", "c" };
            foreach (var (l, r, depth) in pairs)
            {
                var left = depth > 0 && reachable.Count > 3 ? reachable[^1] : l.ToString();
                var key = (left, r.ToString());
                if (ranks.TryAdd(key, ranks.Count))
                    reachable.Add(left + r);
            }

            return ranks;
        });

    [Fact]
    public void A_tie_merges_the_leftmost_pair() =>
        Bpe.Merge(["a", "a", "a"], new Dictionary<(string, string), int> { [("a", "a")] = 0 }).Should().Equal("aa", "a");

    [Fact]
    public void The_lower_ranked_merge_goes_first()
    {
        var ranks = new Dictionary<(string, string), int> { [("b", "c")] = 0, [("a", "b")] = 1, [("a", "bc")] = 2 };

        Bpe.Merge(["a", "b", "c"], ranks).Should().Equal("abc");
    }

    [Fact]
    public void Merging_keeps_the_text() =>
        Gen.Select(Word, Ranks).Sample((word, ranks) => string.Concat(Bpe.Merge(word, ranks)) == string.Concat(word));

    [Fact]
    public void No_adjacent_pair_is_left_with_a_merge() =>
        Gen.Select(Word, Ranks).Sample((word, ranks) =>
        {
            var merged = Bpe.Merge(word, ranks);
            return merged.Zip(merged.Skip(1)).All(p => !ranks.ContainsKey(p));
        });

    [Fact]
    public void It_matches_merging_the_best_pair_one_at_a_time() =>
        Gen.Select(Word, Ranks).Sample((word, ranks) => Bpe.Merge(word, ranks).SequenceEqual(Naive(word, ranks)));

    /// <summary>The definition: merge the pair with the lowest rank, the leftmost on a tie, until none is left.</summary>
    private static List<string> Naive(IReadOnlyList<string> word, IReadOnlyDictionary<(string, string), int> ranks)
    {
        var symbols = word.ToList();
        while (true)
        {
            var best = -1;
            for (var i = 0; i + 1 < symbols.Count; i++)
                if (ranks.TryGetValue((symbols[i], symbols[i + 1]), out var rank)
                    && (best < 0 || rank < ranks[(symbols[best], symbols[best + 1])]))
                    best = i;
            if (best < 0)
                return symbols;
            symbols[best] += symbols[best + 1];
            symbols.RemoveAt(best + 1);
        }
    }
}
