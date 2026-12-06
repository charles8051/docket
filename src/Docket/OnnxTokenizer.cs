using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.Tokenizers;

namespace Docket;

/// <summary>
/// Shell: turns text into the token ids a catalogued embedder reads, wrapped in its classification and separator
/// tokens. A model ships either a BERT WordPiece <c>vocab.txt</c> or a byte-level BPE <c>tokenizer.json</c>.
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
        return File.Exists(json) ? ByteLevelBpe.Load(json) : new WordPiece(Path.Combine(dir, "vocab.txt"));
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

        public static ByteLevelBpe Load(string path)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = doc.RootElement;
            var model = root.GetProperty("model");
            Require(model.GetProperty("type").GetString() == "BPE", path, "model is not BPE");
            Require(root.GetProperty("pre_tokenizer") is var pre && pre.GetProperty("type").GetString() == "ByteLevel"
                && !pre.GetProperty("add_prefix_space").GetBoolean()
                && (!pre.TryGetProperty("use_regex", out var regex) || regex.GetBoolean()),
                path, "pre-tokenizer is not byte-level with the GPT-2 split and no prefix space");
            Require(root.GetProperty("normalizer") is { ValueKind: JsonValueKind.Object } normalizer
                && normalizer.GetProperty("type").GetString() == "NFC", path, "normalizer is not NFC");

            var vocab = model.GetProperty("vocab").EnumerateObject().Select(p => KeyValuePair.Create(p.Name, p.Value.GetInt32())).ToList();
            var merges = model.GetProperty("merges").EnumerateArray().Select(m => m.ValueKind == JsonValueKind.Array
                ? $"{m[0].GetString()} {m[1].GetString()}"
                : m.GetString()!).ToList();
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
            var added = new Regex(string.Join('|', special.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)), RegexOptions.Compiled);
            return new ByteLevelBpe(BpeTokenizer.Create(options), added, special, special["[CLS]"], special["[SEP]"], special["[PAD]"]);
        }

        private static void Require(bool ok, string path, string why)
        {
            if (!ok)
                throw new InvalidDataException($"{path}: docket reads only GPT-2 style byte-level BPE tokenizers; {why}");
        }
    }
}
