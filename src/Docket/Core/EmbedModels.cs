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
    public sealed record Model(string Name, string Revision, string License, IReadOnlyList<File> Files, int MaxTokens)
    {
        public long Size => Files.Sum(f => f.Size);
    }

    /// <summary>The query and document prefixes a model was trained with. Docket asks which decision a piece of code
    /// carries out, so the decision is the document for one model family and the query for another.</summary>
    public sealed record Prefixes(string Decision, string Code);

    public const string Default = "coderankembed";

    /// <summary>The default when a GPU provider is registered. GPU providers such as TensorRT-RTX cannot run the int8
    /// export's dynamically quantized operators and leave the whole graph on the CPU, so the GPU gets fp32.</summary>
    public const string GpuDefault = "coderankembed-fp32";

    public static string DefaultFor(bool gpu) => gpu ? GpuDefault : Default;

    private const string Vocab = "https://huggingface.co/nomic-ai/CodeRankEmbed/resolve/3c4b60807d71f79b43f3c4363786d9493691f8b1/vocab.txt";
    private const string VocabSha = "07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3";

    /// <summary>
    /// nomic-ai/CodeRankEmbed (MIT) exported to ONNX by third parties. The tokenizer vocabulary comes from nomic-ai's
    /// own repository. The int8 export is the default: a quarter of the download. Its flags mostly match fp32's.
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
    ];

    public static Model? Find(string name) =>
        Catalog.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The prefixes for a model, by name. CodeRankEmbed embeds code as the document and a description as the query.
    /// Nomic's text embedders take a prefix on both sides; the code asks which decision it carries out. Other models
    /// take none.
    /// </summary>
    public static Prefixes PrefixesFor(string model)
    {
        if (model.Contains("coderankembed", StringComparison.OrdinalIgnoreCase))
            return new("Represent this query for searching relevant code: ", "");
        if (model.Contains("nomic", StringComparison.OrdinalIgnoreCase))
            return new("search_document: ", "search_query: ");
        return new("", "");
    }
}
