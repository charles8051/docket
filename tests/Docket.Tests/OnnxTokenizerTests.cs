using System.Text.Json;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The two tokenizer files an embedder can ship, against small synthetic vocabularies.</summary>
public sealed class OnnxTokenizerTests : IDisposable
{
    private const int Cls = 300, Sep = 301, Pad = 302, TwoSpaces = 303, ThreeSpaces = 304, Ab = 256;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "docket-tokenizer-" + Guid.NewGuid().ToString("N"));

    public OnnxTokenizerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Byte_level_text_is_merged_and_wrapped_in_the_classification_and_separator_tokens()
    {
        var tokenizer = ByteLevel();

        tokenizer.Encode("ab", 16).Should().Equal(Cls, Ab, Sep);
        tokenizer.PaddingId.Should().Be(Pad);
    }

    [Fact]
    public void Added_tokens_are_cut_out_leftmost_and_longest()
    {
        var tokenizer = ByteLevel();

        tokenizer.Encode("a   b", 16).Should().Equal(Cls, Byte('a'), ThreeSpaces, Byte('b'), Sep);
        tokenizer.Encode("a  b", 16).Should().Equal(Cls, Byte('a'), TwoSpaces, Byte('b'), Sep);
    }

    [Fact]
    public void A_long_text_is_cut_to_the_token_limit_with_its_separator_kept()
    {
        ByteLevel().Encode("cccccc", 4).Should().Equal(Cls, Byte('c'), Byte('c'), Sep);
    }

    [Fact]
    public void Text_is_composed_before_it_is_tokenized()
    {
        var tokenizer = ByteLevel();

        tokenizer.Encode("é", 16).Should().Equal(tokenizer.Encode("é", 16));
    }

    [Fact]
    public void A_tokenizer_of_another_shape_is_refused()
    {
        Write(preTokenizer: new { type = "Whitespace" });

        var open = () => OnnxTokenizer.Open(_dir);

        open.Should().Throw<InvalidDataException>().WithMessage("*byte-level*");
    }

    [Fact]
    public void A_byte_level_tokenizer_without_the_split_pattern_is_refused()
    {
        Write(preTokenizer: new { type = "ByteLevel", add_prefix_space = false, trim_offsets = true, use_regex = false });

        var open = () => OnnxTokenizer.Open(_dir);

        open.Should().Throw<InvalidDataException>().WithMessage("*GPT-2 split*");
    }

    [Fact]
    public void A_vocab_file_is_read_as_lower_cased_word_pieces()
    {
        File.WriteAllLines(Path.Combine(_dir, "vocab.txt"), ["[PAD]", "[UNK]", "[CLS]", "[SEP]", "[MASK]", "hello"]);

        var tokenizer = OnnxTokenizer.Open(_dir);

        tokenizer.Encode("Hello", 16).Should().Equal(2, 5, 3);
        tokenizer.PaddingId.Should().Be(0);
    }

    [Fact]
    public void SentencePiece_text_marks_spaces_and_merges_in_rank_order()
    {
        var tokenizer = SentencePieceBpe();

        tokenizer.Encode("ab ab", 16).Should().Equal(2, 303, 304, 1);
        tokenizer.PaddingId.Should().Be(0);
    }

    [Fact]
    public void A_character_outside_the_vocabulary_falls_back_to_its_bytes() =>
        SentencePieceBpe().Encode("aé", 16).Should().Equal(2, 301, 10 + 0xC3, 10 + 0xA9, 1);

    [Fact]
    public void A_long_SentencePiece_text_keeps_its_end_token() =>
        SentencePieceBpe().Encode("ab ab ab", 4).Should().Equal(2, 303, 304, 1);

    /// <summary>A Gemma-style tokenizer.json: specials 0 to 3, the 256 byte tokens from 10, and two merges.</summary>
    private OnnxTokenizer SentencePieceBpe()
    {
        var vocab = new Dictionary<string, int> { ["<pad>"] = 0, ["<eos>"] = 1, ["<bos>"] = 2, ["<unk>"] = 3 };
        for (var b = 0; b < 256; b++)
            vocab[$"<0x{b:X2}>"] = 10 + b;
        vocab["▁"] = 300;
        vocab["a"] = 301;
        vocab["b"] = 302;
        vocab["ab"] = 303;
        vocab["▁ab"] = 304;
        var json = new
        {
            added_tokens = new[] { "<pad>", "<eos>", "<bos>", "<unk>" }.Select(t => new { id = vocab[t], content = t, special = true }),
            normalizer = new { type = "Replace", pattern = new { String = " " }, content = "▁" },
            pre_tokenizer = new { type = "Split", pattern = new { String = " " }, behavior = "MergedWithPrevious", invert = false },
            model = new { type = "BPE", byte_fallback = true, vocab, merges = new[] { new[] { "a", "b" }, new[] { "▁", "ab" } } },
        };
        File.WriteAllText(Path.Combine(_dir, "tokenizer.json"), JsonSerializer.Serialize(json));
        return OnnxTokenizer.Open(_dir);
    }

    private OnnxTokenizer ByteLevel()
    {
        Write(preTokenizer: new { type = "ByteLevel", add_prefix_space = false, trim_offsets = true, use_regex = true });
        return OnnxTokenizer.Open(_dir);
    }

    /// <summary>A tokenizer.json with the 256 byte symbols as ids 0 to 255, one merge, and the added tokens above.</summary>
    private void Write(object preTokenizer)
    {
        var vocab = Enumerable.Range(0, 256).ToDictionary(b => Symbol((byte)b).ToString(), b => b);
        vocab["ab"] = Ab;
        var added = new (int Id, string Content, bool Special)[]
        {
            (Cls, "[CLS]", true), (Sep, "[SEP]", true), (Pad, "[PAD]", true), (TwoSpaces, "  ", false), (ThreeSpaces, "   ", false),
        };
        var json = new
        {
            added_tokens = added.Select(a => new { id = a.Id, content = a.Content, special = a.Special }),
            normalizer = new { type = "NFC" },
            pre_tokenizer = preTokenizer,
            model = new { type = "BPE", vocab, merges = new[] { new[] { "a", "b" } } },
        };
        File.WriteAllText(Path.Combine(_dir, "tokenizer.json"), JsonSerializer.Serialize(json));
    }

    private static int Byte(char c) => c;

    /// <summary>GPT-2's printable stand-in for a byte.</summary>
    private static char Symbol(byte b)
    {
        static bool Printable(int x) => x is >= '!' and <= '~' or >= '¡' and <= '¬' or >= '®' and <= 'ÿ';
        if (Printable(b))
            return (char)b;
        var n = Enumerable.Range(0, b).Count(x => !Printable(x));
        return (char)(256 + n);
    }
}
