namespace Docket.Core;

/// <summary>
/// The embedders docket can run on this machine, each pinned to a repository revision and file hashes, and the input
/// prefixes every embedder expects. Pure: the shell downloads, caches and runs what is listed here.
/// </summary>
public static class EmbedModels
{
    /// <summary>A file of a model. <paramref name="Url"/> names a fixed revision, so the hash cannot drift.</summary>
    public sealed record File(string Name, string Url, string Sha256, long Size);

    /// <param name="Revision">The source repository's commit, part of the cache path so a new pin never reuses old files.</param>
    /// <param name="MaxTokens">Tokens embedded per text, special tokens included; the rest is cut.</param>
    /// <param name="CiteMargin">How far another decision must beat the cited one before the citation is flagged.
    /// Models spread their similarities differently, so each gets its own.</param>
    /// <param name="Export">Names the export when a name and revision once named a different one, so vectors cached
    /// for the old export are not reused.</param>
    public sealed record Model(string Name, string Revision, string License, IReadOnlyList<File> Files, int MaxTokens,
        double CiteMargin = DefaultCiteMargin, string? Export = null)
    {
        public long Size => Files.Sum(f => f.Size);

        /// <summary>The revision part of an embedding cache key.</summary>
        public string CacheRevision => Export is null ? Revision : $"{Revision}+{Export}";
    }

    /// <summary>The query and document prefixes a model was trained with. Docket asks which decision a piece of code
    /// carries out, so the decision is the document for one model family and the query for another.</summary>
    public sealed record Prefixes(string Decision, string Code);

    /// <summary>How many models rank the citations. Each level adds a model that flags different citations.</summary>
    public enum Effort { Standard, Extra, Max }

    /// <summary>The cite margin for a model docket does not catalog.</summary>
    public const double DefaultCiteMargin = 0.05;

    /// <summary>
    /// The models an effort level runs, strongest first: EmbeddingGemma 2, then gte-modernbert, then CodeRankEmbed. A GPU
    /// gets each family's fp32 export. GPU providers such as TensorRT-RTX cannot run the int8 exports' quantized
    /// operators and leave the whole graph on the CPU, where the int8 export is the smaller download.
    /// </summary>
    public static IReadOnlyList<string> ForEffort(Effort effort, bool gpu)
    {
        var suffix = gpu ? "-fp32" : "";
        string[] families = ["embeddinggemma-2", "gte-modernbert", "coderankembed"];
        var count = effort switch { Effort.Standard => 1, Effort.Extra => 2, _ => 3 };
        return [.. families.Take(count).Select(f => f + suffix)];
    }

    private const string Vocab = "https://huggingface.co/nomic-ai/CodeRankEmbed/resolve/3c4b60807d71f79b43f3c4363786d9493691f8b1/vocab.txt";
    private const string VocabSha = "07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3";

    /// <summary>
    /// Each family's int8 export under its plain name and its fp32 export as <c>-fp32</c>. nomic-ai/CodeRankEmbed (MIT)
    /// is exported to ONNX by third parties with the tokenizer vocabulary from nomic-ai's own repository.
    /// Alibaba-NLP/gte-modernbert-base (Apache-2.0) flags different citations from CodeRankEmbed; its margin is half
    /// CodeRankEmbed's, which flags about as many. Each int8 export is a quarter of its fp32 download or less.
    /// </summary>
    public static readonly IReadOnlyList<Model> Catalog =
    [
        new("coderankembed", "e74f446dc6e67e29fcee77213472c142f73a6bbb", "MIT",
        [
            new("model.onnx", "https://huggingface.co/mrsladoje/CodeRankEmbed-onnx-int8/resolve/e74f446dc6e67e29fcee77213472c142f73a6bbb/onnx/model.onnx",
                "4eae31d09b1843103a1ebd5e2b2e24b5a5cad441a33906b35b12b1e2ed91d1db", 138_619_279),
            new("vocab.txt", Vocab, VocabSha, 231_508),
        ], MaxTokens: 1024),
        new("coderankembed-fp32", "151669b173750250e611e1be00c812f112ea6020", "MIT",
        [
            new("model.onnx", "https://huggingface.co/jamie8johnson/CodeRankEmbed-onnx/resolve/151669b173750250e611e1be00c812f112ea6020/onnx/model.onnx",
                "a5454ae55b5ee6888b8f59f30c645c9da1c6ac887627b84dc62b30064bce9546", 547_715_715),
            new("vocab.txt", Vocab, VocabSha, 231_508),
        ], MaxTokens: 1024),
        new("gte-modernbert", "e7f32e3c00f91d699e8c43b53106206bcc72bb22", "Apache-2.0",
        [
            new("model.onnx", $"{Gte}/onnx/model_int8.onnx", "bae96b276d342bf86eeee07c1bdbc0c75bb82bf4033941aab7fabc1e33ee3b44", 150_218_016),
            new("tokenizer.json", $"{Gte}/tokenizer.json", GteTokenizerSha, 3_583_228),
        ], MaxTokens: 1024, CiteMargin: 0.025),
        new("gte-modernbert-fp32", "e7f32e3c00f91d699e8c43b53106206bcc72bb22", "Apache-2.0",
        [
            new("model.onnx", $"{Gte}/onnx/model.onnx", "947f31df7effaeec4edb57c50e4ed7e0f2034d9336063f92615b92e3e0d24d78", 596_392_315),
            new("tokenizer.json", $"{Gte}/tokenizer.json", GteTokenizerSha, 3_583_228),
        ], MaxTokens: 1024, CiteMargin: 0.025),
        new("embeddinggemma-2-fp32", "daa72c51243991dfcaf9f9137d2c573d8f7790c0", "Apache-2.0",
        [
            new("model.onnx", $"{Gemma}/onnx/model.onnx", "bc47de15f81208a5c99e5ab10f746d5e33b51ea228b7dc0bef9c133a94f1c1c3", 421_421),
            new("model.onnx_data", $"{Gemma}/onnx/model.onnx_data", "9fd452bfc6916e5a92f080f8dada35598ca4512b21c65897d4c5974d5f9630a2", 1_084_170_240),
            new("tokenizer.json", $"{Gemma}/tokenizer.json", GemmaTokenizerSha, 32_170_510),
        ], MaxTokens: 1024, CiteMargin: 0.015),
        // int8 keeps 577 of fp32's 584 cite flags; q4 kept 464 and is not offered. Builds of main before 0.12 ran the fp16
        // export under this name and revision, hence the Export.
        new("embeddinggemma-2", "daa72c51243991dfcaf9f9137d2c573d8f7790c0", "Apache-2.0",
        [
            new("model.onnx", $"{Gemma}/onnx/model_quantized.onnx", "d06edd601f851c633a2519304cbeb8dc6170d7ceb61b436625c17fb9b6e74953", 495_165),
            new("model_quantized.onnx_data", $"{Gemma}/onnx/model_quantized.onnx_data", "278a7ff1248c3618e4bd11a607fc54f7bdc7778854230f3956d3f86bd9db4f3b", 313_724_928),
            new("tokenizer.json", $"{Gemma}/tokenizer.json", GemmaTokenizerSha, 32_170_510),
        ], MaxTokens: 1024, CiteMargin: 0.015, Export: "int8"),
    ];

    /// <summary>The text model of google/embeddinggemma-2 (Apache-2.0), exported to ONNX by onnx-community. Its vision and
    /// audio encoders are separate files that docket does not fetch. Each graph keeps its weights in a data file
    /// beside it, under the name the graph refers to.</summary>
    private const string Gemma = "https://huggingface.co/onnx-community/embeddinggemma-2-ONNX/resolve/daa72c51243991dfcaf9f9137d2c573d8f7790c0";
    private const string GemmaTokenizerSha = "4d777ef5bdc1aa36227abdfb77c3e49e7b9c892d16e1b6bda41c393504828be4";

    /// <summary>Alibaba-NLP/gte-modernbert-base (Apache-2.0), with the ONNX exports in its own repository.</summary>
    private const string Gte = "https://huggingface.co/Alibaba-NLP/gte-modernbert-base/resolve/e7f32e3c00f91d699e8c43b53106206bcc72bb22";
    private const string GteTokenizerSha = "6c8aaa9a542084f2457eab775d4eeb51f92a70c0fd9de28d5edb0ddec3c08d30";

    /// <summary>The cite margin for a model, by name; <see cref="DefaultCiteMargin"/> for one not in the catalog.</summary>
    public static double CiteMarginFor(string model) => Find(model)?.CiteMargin ?? DefaultCiteMargin;

    public static Model? Find(string name) =>
        Catalog.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The prefixes for a model, by name. CodeRankEmbed embeds code as the document and a description as the query.
    /// EmbeddingGemma takes its code retrieval prompts. Other models take none.
    /// </summary>
    public static Prefixes PrefixesFor(string model)
    {
        if (model.Contains("coderankembed", StringComparison.OrdinalIgnoreCase))
            return new("Represent this query for searching relevant code: ", "");
        if (model.Contains("embeddinggemma", StringComparison.OrdinalIgnoreCase))
            return new("task: code retrieval | query: ", "title: none | text: ");
        return new("", "");
    }
}
