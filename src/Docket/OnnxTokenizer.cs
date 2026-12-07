using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.Tokenizers;

namespace Docket;

/// <summary>
/// Shell: turns text into the token ids a catalogued embedder reads, wrapped in its classification and separator
/// tokens. A model ships a BERT WordPiece <c>vocab.txt</c>, or a <c>tokenizer.json</c> holding GPT-2 byte-level BPE or
/// BPE converted from SentencePiece.
/// </summary>
internal abstract class OnnxTokenizer
{
    public abstract long PaddingId { get; }

    /// <summary>The ids of <paramref name="text"/>, cut so that the whole sequence holds at most <paramref name="maxTokens"/>.</summary>
    public abstract long[] Encode(string text, int maxTokens);

    /// <summary>The tokenizer for the files in <paramref name="dir"/>: <c>tokenizer.json</c> when present, else <c>vocab.txt</c>.</summary>
    public static OnnxTokenizer Open(string dir)
    {
        var json = Path.Combine(dir, "tokenizer.json");
        if (!File.Exists(json))
            return new WordPiece(Path.Combine(dir, "vocab.txt"));
        using var doc = JsonDocument.Parse(File.ReadAllBytes(json));
        return doc.RootElement.GetProperty("model").TryGetProperty("byte_fallback", out var fallback) && fallback.GetBoolean()
            ? SentencePieceBpe.Load(json, doc.RootElement)
            : ByteLevelBpe.Load(json, doc.RootElement);
    }

    /// <summary>
    /// A Hugging Face <c>tokenizer.json</c> converted from SentencePiece BPE, as Gemma ships: spaces become
    /// <c>▁</c>, the whole text is one word for BPE, a character outside the vocabulary falls back to its UTF-8
    /// bytes, and a <c>&lt;bos&gt; text &lt;eos&gt;</c> template wraps it. Padding is <c>&lt;pad&gt;</c>.
    /// </summary>
    private sealed class SentencePieceBpe(IReadOnlyDictionary<(string, string), int> ranks, IReadOnlyDictionary<string, int> vocab, Regex added,
        IReadOnlyDictionary<string, int> addedIds, long bos, long eos, long pad) : OnnxTokenizer
    {
        public override long PaddingId => pad;

        public override long[] Encode(string text, int maxTokens)
        {
            var body = new List<long>();
            var at = 0;
            foreach (Match m in added.Matches(text))
            {
                Piece(text[at..m.Index], body);
                body.Add(addedIds[m.Value]);
                at = m.Index + m.Length;
            }

            Piece(text[at..], body);
            return [bos, .. body.Take(maxTokens - 2), eos];
        }

        /// <summary>BPE over runs of known characters; each unknown character becomes its byte tokens.</summary>
        private void Piece(string piece, List<long> into)
        {
            piece = piece.Replace(' ', '▁');
            var run = new StringBuilder();
            Span<byte> bytes = stackalloc byte[4];
            foreach (var rune in piece.EnumerateRunes())
            {
                var symbol = rune.ToString();
                if (vocab.ContainsKey(symbol))
                {
                    run.Append(symbol);
                    continue;
                }

                Flush();
                var n = rune.EncodeToUtf8(bytes);
                foreach (var b in bytes[..n])
                    into.Add(vocab[$"<0x{b:X2}>"]);
            }

            Flush();

            void Flush()
            {
                if (run.Length > 0)
                {
                    var symbols = run.ToString().EnumerateRunes().Select(r => r.ToString()).ToList();
                    into.AddRange(Core.Bpe.Merge(symbols, ranks).Select(t => (long)vocab[t]));
                }

                run.Clear();
            }
        }

        public static SentencePieceBpe Load(string path, JsonElement root)
        {
            var model = root.GetProperty("model");
            Require(model.GetProperty("type").GetString() == "BPE", path, "model is not BPE");
            Require(root.GetProperty("normalizer") is { ValueKind: JsonValueKind.Object } normalizer
                && normalizer.GetProperty("type").GetString() == "Replace"
                && normalizer.GetProperty("pattern").GetProperty("String").GetString() == " "
                && normalizer.GetProperty("content").GetString() == "▁", path, "normalizer does not replace spaces with ▁");
            Require(root.GetProperty("pre_tokenizer") is { ValueKind: JsonValueKind.Object } pre
                && pre.GetProperty("type").GetString() == "Split" && pre.GetProperty("pattern").GetProperty("String").GetString() == " ",
                path, "pre-tokenizer splits on something other than spaces, which the normalizer has already replaced");

            var vocab = model.GetProperty("vocab").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32(), StringComparer.Ordinal);
            var ranks = new Dictionary<(string, string), int>();
            foreach (var (merge, rank) in Merges(model).Select((m, i) => (m.Split(' ', 2), i)))
                ranks.TryAdd((merge[0], merge[1]), rank);
            var addedIds = root.GetProperty("added_tokens").EnumerateArray()
                .ToDictionary(t => t.GetProperty("content").GetString()!, t => t.GetProperty("id").GetInt32());
            Require(addedIds.ContainsKey("<bos>") && addedIds.ContainsKey("<eos>") && addedIds.ContainsKey("<pad>"), path,
                "it lacks <bos>, <eos> or <pad>");
            Require(Enumerable.Range(0, 256).All(b => vocab.ContainsKey($"<0x{b:X2}>")), path, "it lacks the 256 byte tokens");

            return new SentencePieceBpe(ranks, vocab, AddedPattern(addedIds.Keys), addedIds, addedIds["<bos>"], addedIds["<eos>"], addedIds["<pad>"]);
        }
    }

    private sealed class WordPiece(string vocab) : OnnxTokenizer
    {
        private readonly BertTokenizer tokenizer = BertTokenizer.Create(vocab, new BertOptions { LowerCaseBeforeTokenization = true });

        public override long PaddingId => tokenizer.PaddingTokenId;

        public override long[] Encode(string text, int maxTokens)
        {
            var body = tokenizer.EncodeToIds(text, maxTokens - 2, addSpecialTokens: false, out _, out _);
            return [tokenizer.ClassificationTokenId, .. body.Select(i => (long)i), tokenizer.SeparatorTokenId];
        }
    }

    /// <summary>
    /// A Hugging Face <c>tokenizer.json</c> of the GPT-2 kind: NFC, the GPT-2 split pattern, byte-level BPE, and a
    /// <c>[CLS] text [SEP]</c> template. Other shapes are refused rather than tokenized differently from training.
    /// </summary>
    private sealed class ByteLevelBpe(Tokenizer tokenizer, Regex added, IReadOnlyDictionary<string, int> addedIds, long cls, long sep, long pad)
        : OnnxTokenizer
    {
        private static readonly Regex Gpt2Split = new(
            @"'s|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+", RegexOptions.Compiled);

        public override long PaddingId => pad;

        /// <summary>Added tokens, such as runs of spaces, are cut out first, leftmost and longest, as Hugging Face
        /// tokenizers does; the text between them goes through BPE.</summary>
        public override long[] Encode(string text, int maxTokens)
        {
            text = text.Normalize(NormalizationForm.FormC);
            var body = new List<long>();
            var at = 0;
            foreach (Match m in added.Matches(text))
            {
                Bpe(text[at..m.Index], body);
                body.Add(addedIds[m.Value]);
                at = m.Index + m.Length;
            }

            Bpe(text[at..], body);
            return [cls, .. body.Take(maxTokens - 2), sep];
        }

        private void Bpe(string piece, List<long> into)
        {
            if (piece.Length > 0)
                into.AddRange(tokenizer.EncodeToIds(piece).Select(i => (long)i));
        }

        public static ByteLevelBpe Load(string path, JsonElement root)
        {
            var model = root.GetProperty("model");
            Require(model.GetProperty("type").GetString() == "BPE", path, "model is not BPE");
            Require(root.GetProperty("pre_tokenizer") is var pre && pre.GetProperty("type").GetString() == "ByteLevel"
                && !pre.GetProperty("add_prefix_space").GetBoolean()
                && (!pre.TryGetProperty("use_regex", out var regex) || regex.GetBoolean()),
                path, "pre-tokenizer is not byte-level with the GPT-2 split and no prefix space");
            Require(root.GetProperty("normalizer") is { ValueKind: JsonValueKind.Object } normalizer
                && normalizer.GetProperty("type").GetString() == "NFC", path, "normalizer is not NFC");

            var vocab = model.GetProperty("vocab").EnumerateObject().Select(p => KeyValuePair.Create(p.Name, p.Value.GetInt32())).ToList();
            var merges = Merges(model);
            var special = root.GetProperty("added_tokens").EnumerateArray()
                .ToDictionary(t => t.GetProperty("content").GetString()!, t => t.GetProperty("id").GetInt32());
            Require(special.ContainsKey("[CLS]") && special.ContainsKey("[SEP]") && special.ContainsKey("[PAD]"), path,
                "it lacks [CLS], [SEP] or [PAD]");

            var options = new BpeOptions(vocab)
            {
                Merges = merges,
                ByteLevel = true,
                PreTokenizer = new RegexPreTokenizer(Gpt2Split, null),
            };
            return new ByteLevelBpe(BpeTokenizer.Create(options), AddedPattern(special.Keys), special, special["[CLS]"], special["[SEP]"], special["[PAD]"]);
        }
    }

    private static List<string> Merges(JsonElement model) =>
        model.GetProperty("merges").EnumerateArray().Select(m => m.ValueKind == JsonValueKind.Array
            ? $"{m[0].GetString()} {m[1].GetString()}"
            : m.GetString()!).ToList();

    /// <summary>Added tokens, longest first, so a match is leftmost and longest as in Hugging Face tokenizers.</summary>
    private static Regex AddedPattern(IEnumerable<string> tokens) =>
        new(string.Join('|', tokens.OrderByDescending(k => k.Length).Select(Regex.Escape)), RegexOptions.Compiled);

    private static void Require(bool ok, string path, string why)
    {
        if (!ok)
            throw new InvalidDataException($"{path}: docket reads GPT-2 byte-level and SentencePiece BPE tokenizers only; {why}");
    }
}
