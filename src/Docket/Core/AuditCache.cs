using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Docket.Core;

/// <summary>
/// What <c>docket audit</c> may reuse from earlier runs: embedding vectors and the judge's replies, each stored under
/// a key that hashes every input that shapes it. A changed input is a new key, so an entry is never invalidated, only
/// left unused until it ages out. Pure: the shell reads, writes and deletes the entries.
/// </summary>
public static class AuditCache
{
    /// <summary>
    /// Part of every verdict key. Raise it when a change to how a reply is read or acted on should ask afresh even though
    /// the prompts are unchanged; a change to the prompt text needs no bump, since the prompts are hashed.
    /// </summary>
    public const int PromptVersion = 1;

    /// <summary>An entry not used for this long is deleted by the next sweep.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    /// <summary>How often a sweep runs, and how stale an entry's last-used time may get before a hit refreshes it.</summary>
    public static readonly TimeSpan Resolution = TimeSpan.FromDays(1);

    /// <summary>
    /// The key of one embedding.
    /// </summary>
    /// <param name="source">Where the embedder runs: <c>onnx</c>, <c>openrouter</c> or the local endpoint. The same
    /// name behind two services may be two sets of weights.</param>
    /// <param name="model">The embedder model's name.</param>
    /// <param name="revision">The catalogued revision of an onnx model; null for one behind an API.</param>
    /// <param name="text">The exact text embedded, its prefix included.</param>
    public static string EmbedKey(string source, string model, string? revision, string text) =>
        Key("embed", EmbedVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), source, model, revision ?? "", text);

    /// <summary>
    /// Part of every embedding key. Raise it when docket changes how it turns text into a vector (tokenizing, pooling,
    /// normalizing), so vectors from the old pipeline are not reused.
    /// </summary>
    public const int EmbedVersion = 1;

    /// <summary>
    /// The cached vectors fit to use: every value finite, and all of one length. That is <paramref name="length"/> when
    /// given, the length of vectors the embedder just produced; otherwise the length most of them share (the longer on a
    /// tie). The rest are misses, embedded afresh.
    /// </summary>
    public static IReadOnlyDictionary<string, float[]> Usable(IReadOnlyDictionary<string, float[]> cached, int? length = null)
    {
        var finite = cached.Where(e => e.Value.Length > 0 && e.Value.All(float.IsFinite)).ToList();
        if (finite.Count == 0)
            return new Dictionary<string, float[]>(StringComparer.Ordinal);
        var wanted = length ?? finite.GroupBy(e => e.Value.Length).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;
        return finite.Where(e => e.Value.Length == wanted).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// The key of one judge reply. The prompts carry the code window and both decisions' text, so a change to any of
    /// them, or to the path or line the prompt names, asks afresh.
    /// </summary>
    /// <param name="check"><c>cite</c> or <c>drift</c>.</param>
    /// <param name="judge">The hosted model's id.</param>
    public static string VerdictKey(string check, string judge, string system, string user) =>
        Key("verdict", check, judge, PromptVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), system, user);

    /// <summary>
    /// SHA-256, as <see cref="Reviews.Hash"/>, kept whole: a review hash need only differ within one finding's identity,
    /// a cache key across everything ever cached. Each field is its length and then its UTF-16 code units, so no two
    /// field lists share an encoding, lone surrogates included.
    /// </summary>
    private static string Key(params string[] fields)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[4];
        foreach (var field in fields)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, field.Length);
            sha.AppendData(length);
            sha.AppendData(MemoryMarshal.AsBytes(field.AsSpan()));
        }

        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private static ReadOnlySpan<byte> VectorMagic => "DKV1"u8;

    private const int ChecksumLength = 8;

    /// <summary>
    /// A vector as stored: <c>DKV1</c>, the number of floats, the floats little-endian, then the first eight bytes of a
    /// SHA-256 of everything before them. <see cref="DecodeVector"/> refuses anything else.
    /// </summary>
    public static byte[] EncodeVector(float[] vector)
    {
        var bytes = new byte[VectorMagic.Length + sizeof(int) + vector.Length * sizeof(float) + ChecksumLength];
        var span = bytes.AsSpan();
        VectorMagic.CopyTo(span);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span[VectorMagic.Length..], vector.Length);
        var body = span[(VectorMagic.Length + sizeof(int))..^ChecksumLength];
        for (var i = 0; i < vector.Length; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(body[(i * sizeof(float))..], vector[i]);
        SHA256.HashData(span[..^ChecksumLength])[..ChecksumLength].CopyTo(span[^ChecksumLength..]);
        return bytes;
    }

    /// <summary>The vector <see cref="EncodeVector"/> stored, or null when the bytes are empty, truncated, altered or of
    /// another format.</summary>
    public static float[]? DecodeVector(ReadOnlySpan<byte> bytes)
    {
        var header = VectorMagic.Length + sizeof(int);
        if (bytes.Length < header + ChecksumLength || !bytes.StartsWith(VectorMagic))
            return null;
        var count = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes[VectorMagic.Length..]);
        if (count <= 0 || (long)count * sizeof(float) != bytes.Length - header - ChecksumLength)
            return null;
        if (!SHA256.HashData(bytes[..^ChecksumLength]).AsSpan(0, ChecksumLength).SequenceEqual(bytes[^ChecksumLength..]))
            return null;
        var vector = new float[count];
        for (var i = 0; i < count; i++)
            vector[i] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(bytes[(header + i * sizeof(float))..]);
        return vector;
    }

    /// <summary>The keys to compute: each key the cache lacks, once, in the order first seen.</summary>
    public static IReadOnlyList<string> Misses<T>(IReadOnlyList<string> keys, IReadOnlyDictionary<string, T> cached) =>
        keys.Where(k => !cached.ContainsKey(k)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The value for each key, from the cache or from what was computed for the misses.</summary>
    /// <exception cref="KeyNotFoundException">A key is in neither.</exception>
    public static IReadOnlyList<T> Assemble<T>(IReadOnlyList<string> keys, IReadOnlyDictionary<string, T> cached, IReadOnlyDictionary<string, T> computed) =>
        keys.Select(k => cached.TryGetValue(k, out var v) ? v : computed[k]).ToList();

    /// <summary>Which items a judging pass answers from the cache, which it asks the model about, and which it skips.</summary>
    /// <param name="Cached">Indexes answered from the cache. They cost nothing, so the budget does not count them.</param>
    /// <param name="Ask">Indexes to ask about, at most the budget, in item order.</param>
    /// <param name="Skipped">Indexes past the budget.</param>
    public sealed record AskPlan(IReadOnlyList<int> Cached, IReadOnlyList<int> Ask, IReadOnlyList<int> Skipped)
    {
        /// <summary>The indexes that get an answer, in item order.</summary>
        public IReadOnlyList<int> Answered => [.. Cached.Concat(Ask).Order()];
    }

    public static AskPlan PlanAsks(IReadOnlyList<string> keys, Func<string, bool> isCached, int budget)
    {
        var cached = new List<int>();
        var ask = new List<int>();
        var skipped = new List<int>();
        for (var i = 0; i < keys.Count; i++)
        {
            if (isCached(keys[i]))
                cached.Add(i);
            else if (ask.Count < budget)
                ask.Add(i);
            else
                skipped.Add(i);
        }

        return new AskPlan(cached, ask, skipped);
    }

    /// <summary>Whether a sweep for unused entries is due, given when the last one ran.</summary>
    public static bool SweepDue(DateTime? lastSweep, DateTime now) => lastSweep is not { } last || now - last >= Resolution || last > now;

    /// <summary>Whether an entry last used at <paramref name="lastUsed"/> has gone unused long enough to delete.</summary>
    public static bool Expired(DateTime lastUsed, DateTime now) => now - lastUsed > MaxAge;

    /// <summary>Whether a hit should record its use. Recording once per <see cref="Resolution"/> keeps a warm run from
    /// writing to every entry it reads.</summary>
    public static bool Refresh(DateTime lastUsed, DateTime now) => now - lastUsed >= Resolution || lastUsed > now;
}
