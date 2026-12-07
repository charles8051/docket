using System.Security.Cryptography;
using Docket.Core;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Docket;

/// <summary>
/// Shell: runs a catalogued embedder on this machine with ONNX Runtime. Nothing it embeds leaves the
/// machine. The vector is the graph's own <c>sentence_embedding</c> when it has one, else the classification token's final
/// hidden state, scaled to unit length.
/// </summary>
internal sealed class OnnxEmbedder : IDisposable
{
    private const int Batch = 16;

    private readonly InferenceSession session;
    private readonly OnnxTokenizer tokenizer;
    private readonly int maxTokens;
    private readonly bool wantsTypeIds;
    private readonly IReadOnlyList<(string Name, int Width)> emptyInputs;
    private readonly string? pooledOutput;

    private OnnxEmbedder(EmbedModels.Model model, string dir)
    {
        (session, var policy) = OpenSession(Graph(dir));
        tokenizer = OnnxTokenizer.Open(dir);
        maxTokens = model.MaxTokens;
        wantsTypeIds = session.InputMetadata.ContainsKey("token_type_ids");
        // A multimodal graph also takes image, video or audio features; text alone passes none of each.
        emptyInputs = [.. session.InputMetadata
            .Where(i => i.Key is not ("input_ids" or "attention_mask" or "token_type_ids")
                && i.Value.ElementType == typeof(float) && i.Value.Dimensions is [_, > 0])
            .Select(i => (i.Key, i.Value.Dimensions[1]))];
        // A graph that pools for itself (mean pooling, a projection) names the result; otherwise the classification
        // token's hidden state is the vector.
        pooledOutput = session.OutputMetadata.ContainsKey("sentence_embedding") ? "sentence_embedding" : null;
        Model = model.Name;
        // ONNX Runtime does not say which provider a policy chose, so the output names the choices, not the pick.
        Where = policy ? $"this machine, choosing among {Devices()}" : "this machine, CPU";
    }

    /// <summary>
    /// The graph to open: the export, or a copy with its rotary nodes in the form TensorRT-RTX imports. The copy is
    /// written beside the export, where it finds the same weights files, and rewritten when the patch changes it.
    /// </summary>
    private static string Graph(string dir)
    {
        var export = Path.Combine(dir, "model.onnx");
        if (RotaryPatch.Apply(File.ReadAllBytes(export)) is not { } patched)
            return export;

        var copy = Path.Combine(dir, "model.rotary.onnx");
        if (!File.Exists(copy) || !File.ReadAllBytes(copy).AsSpan().SequenceEqual(patched))
        {
            var part = $"{copy}.{Environment.ProcessId}.part";
            File.WriteAllBytes(part, patched);
            File.Move(part, copy, overwrite: true);
        }

        return copy;
    }

    /// <summary>
    /// Lets ONNX Runtime place the model, preferring a GPU. It picks among the execution providers this build carries
    /// and those <see cref="GpuProviders"/> registered; with none for a GPU, the policy settles on the CPU. A session
    /// the policy cannot open is opened again with the defaults, which run on the CPU.
    /// </summary>
    /// <returns>The session, and whether it opened under the policy rather than on the CPU defaults.</returns>
    private static (InferenceSession Session, bool Policy) OpenSession(string path)
    {
        _ = GpuProviders.Registered;
        try
        {
            // GPU providers warn about shape profiles they build for themselves; only errors reach the run's output.
            using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            options.SetEpSelectionPolicy(ExecutionProviderDevicePolicy.PREFER_GPU);
            return (new InferenceSession(path, options), true);
        }
        catch (OnnxRuntimeException)
        {
            using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            return (new InferenceSession(path, options), false);
        }
    }

    /// <summary>The execution providers and devices the policy could choose from, for the run's output.</summary>
    private static string Devices()
    {
        try
        {
            var devices = OrtEnv.Instance().GetEpDevices().Select(d => $"{d.EpName} ({d.HardwareDevice.Type})").Distinct().ToList();
            return devices.Count > 0 ? string.Join(", ", devices) : "CPU";
        }
        catch (OnnxRuntimeException)
        {
            return "CPU";
        }
    }

    public string Model { get; }

    /// <summary>Where the text is embedded, for the run's output.</summary>
    public string Where { get; }

    /// <summary>Opens a model from the cache. Call <see cref="ModelCache.UnverifiedAsync"/> first.</summary>
    public static OnnxEmbedder Open(EmbedModels.Model model) => new(model, ModelCache.Directory(model));

    /// <summary>One vector per text, in order.</summary>
    /// <param name="progress">Called with the number of texts embedded so far, after each batch.</param>
    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, Action<int>? progress, CancellationToken ct) =>
        Task.Run(() => Embed(texts, progress, ct), ct);

    private IReadOnlyList<float[]> Embed(IReadOnlyList<string> texts, Action<int>? progress, CancellationToken ct)
    {
        var ids = texts.Select(Encode).ToArray();
        var vectors = new float[texts.Count][];
        // Texts of like length share a batch, so little of each batch is padding.
        var order = Enumerable.Range(0, texts.Count).OrderBy(i => ids[i].Length).ToArray();
        for (var start = 0; start < order.Length; start += Batch)
        {
            ct.ThrowIfCancellationRequested();
            var batch = order.Skip(start).Take(Batch).ToArray();
            var output = Run(batch.Select(i => ids[i]).ToArray());
            for (var b = 0; b < batch.Length; b++)
                vectors[batch[b]] = output[b];
            progress?.Invoke(start + batch.Length);
        }

        return vectors;
    }

    private long[] Encode(string text) => tokenizer.Encode(text, maxTokens);

    private float[][] Run(long[][] batch)
    {
        var width = batch.Max(b => b.Length);
        var shape = new[] { batch.Length, width };
        var inputIds = new DenseTensor<long>(shape);
        var mask = new DenseTensor<long>(shape);
        for (var b = 0; b < batch.Length; b++)
            for (var t = 0; t < width; t++)
            {
                inputIds[b, t] = t < batch[b].Length ? batch[b][t] : tokenizer.PaddingId;
                mask[b, t] = t < batch[b].Length ? 1 : 0;
            }

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
            NamedOnnxValue.CreateFromTensor("attention_mask", mask),
        };
        if (wantsTypeIds)
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(shape)));
        foreach (var (name, features) in emptyInputs)
            inputs.Add(NamedOnnxValue.CreateFromTensor(name, new DenseTensor<float>([0, features])));

        using var results = pooledOutput is null ? session.Run(inputs) : session.Run(inputs, [pooledOutput]);
        var hidden = results[0].AsTensor<float>();
        var dims = hidden.Dimensions;
        var size = dims[^1];
        var vectors = new float[batch.Length][];
        for (var b = 0; b < batch.Length; b++)
        {
            var v = new float[size];
            for (var k = 0; k < size; k++)
                // A model that already pools returns [batch, dim]; otherwise the classification token is position 0.
                v[k] = dims.Length == 2 ? hidden[b, k] : hidden[b, 0, k];
            var norm = MathF.Sqrt(v.Sum(x => x * x));
            if (norm > 0)
                for (var k = 0; k < size; k++)
                    v[k] /= norm;
            vectors[b] = v;
        }

        return vectors;
    }

    public void Dispose() => session.Dispose();
}

/// <summary>
/// Shell: where catalogued models live on this machine, and fetching them. A model is downloaded only when the caller
/// asks. A file is used and kept only when its SHA-256 matches the catalog, checked on every run.
/// </summary>
internal static class ModelCache
{
    /// <summary><c>DOCKET_MODEL_CACHE</c> when set; otherwise the per-user cache directory.</summary>
    public static string Root() =>
        Environment.GetEnvironmentVariable("DOCKET_MODEL_CACHE") is { Length: > 0 } custom ? custom : Path.Combine(UserCache(), "models");

    /// <summary>docket's per-user cache directory: <c>%LOCALAPPDATA%\docket</c> on Windows, otherwise
    /// <c>$XDG_CACHE_HOME/docket</c> or <c>~/.cache/docket</c>.</summary>
    public static string UserCache()
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "docket");
        var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        var cache = xdg is { Length: > 0 } ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        return Path.Combine(cache, "docket");
    }

    public static string Directory(EmbedModels.Model model) => Path.Combine(Root(), model.Name, model.Revision[..12]);

    /// <summary>The files that are missing or whose SHA-256 differs from the catalog. Empty means the model may be
    /// loaded. A cached file is hashed here on every run, so one changed in place is never loaded.</summary>
    public static Task<IReadOnlyList<EmbedModels.File>> UnverifiedAsync(EmbedModels.Model model, CancellationToken ct) =>
        UnverifiedAsync(model, Directory(model), ct);

    internal static async Task<IReadOnlyList<EmbedModels.File>> UnverifiedAsync(EmbedModels.Model model, string dir, CancellationToken ct)
    {
        var bad = new List<EmbedModels.File>();
        foreach (var file in model.Files)
        {
            var path = Path.Combine(dir, file.Name);
            if (new FileInfo(path) is not { Exists: true } info || info.Length != file.Size || await HashAsync(path, ct) != file.Sha256)
                bad.Add(file);
        }

        return bad;
    }

    /// <summary>Fetches each given file, replacing what is cached. A download whose hash differs is deleted.</summary>
    public static async Task DownloadAsync(EmbedModels.Model model, IEnumerable<EmbedModels.File> files, Action<string> log, CancellationToken ct)
    {
        var dir = Directory(model);
        System.IO.Directory.CreateDirectory(dir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        foreach (var file in files)
        {
            var target = Path.Combine(dir, file.Name);
            log($"downloading {file.Name} ({file.Size / 1_000_000.0:0.0} MB) from {new Uri(file.Url).Host}");
            // A staging file of its own, so a concurrent run cannot write into the file this run hashed.
            var part = $"{target}.{Guid.NewGuid():N}.part";
            using (var response = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var sink = File.Create(part);
                await source.CopyToAsync(sink, ct);
            }

            var hash = await HashAsync(part, ct);
            if (hash != file.Sha256)
            {
                File.Delete(part);
                throw new InvalidOperationException($"{file.Name} has SHA-256 {hash}, not the pinned {file.Sha256}; nothing was kept");
            }

            File.Move(part, target, overwrite: true);
        }
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }
}
