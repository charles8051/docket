namespace Docket.Core;

/// <summary>
/// Byte-pair encoding of one word, as Hugging Face tokenizers does it: the adjacent pair whose merge ranks first is
/// merged, the leftmost on a tie, until no adjacent pair has a merge. Pure.
/// </summary>
public static class Bpe
{
    /// <param name="symbols">The word's starting symbols, each in the vocabulary.</param>
    /// <param name="ranks">Each merge's rank, keyed by its left and right symbol.</param>
    /// <returns>The merged symbols, in order.</returns>
    public static IReadOnlyList<string> Merge(IReadOnlyList<string> symbols, IReadOnlyDictionary<(string Left, string Right), int> ranks)
    {
        var n = symbols.Count;
        if (n < 2)
            return symbols;

        var text = symbols.ToArray();
        var next = Enumerable.Range(1, n).ToArray();
        var prev = Enumerable.Range(-1, n).ToArray();
        var alive = Enumerable.Repeat(true, n).ToArray();
        // Each queued pair is (rank, left position) with the two symbols it was queued for, so a pair that a later merge
        // changed is recognized as stale and skipped.
        var queue = new PriorityQueue<(int Left, string A, string B), (int Rank, int Left)>();
        void Offer(int left)
        {
            var right = next[left];
            if (right < n && ranks.TryGetValue((text[left], text[right]), out var rank))
                queue.Enqueue((left, text[left], text[right]), (rank, left));
        }

        for (var i = 0; i < n - 1; i++)
            Offer(i);

        while (queue.TryDequeue(out var pair, out _))
        {
            var right = next[pair.Left];
            if (!alive[pair.Left] || right >= n || text[pair.Left] != pair.A || text[right] != pair.B)
                continue;

            text[pair.Left] = pair.A + pair.B;
            alive[right] = false;
            next[pair.Left] = next[right];
            if (next[right] < n)
                prev[next[right]] = pair.Left;
            if (prev[pair.Left] >= 0)
                Offer(prev[pair.Left]);
            Offer(pair.Left);
        }

        var merged = new List<string>();
        for (var i = 0; i < n; i = next[i])
            merged.Add(text[i]);
        return merged;
    }
}
