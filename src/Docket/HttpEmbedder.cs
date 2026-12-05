using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Docket;

/// <summary>Shell: turns texts into vectors, one per text, in order.</summary>
internal interface IEmbedder : IDisposable
{
    string Model { get; }

    /// <summary>Where the text goes, for the run's output.</summary>
    string Where { get; }

    /// <summary>The cost the embedder reported in US dollars, or 0.</summary>
    /// <param name="progress">Called with the number of texts embedded so far, after each batch.</param>
    Task<(IReadOnlyList<float[]> Vectors, double Cost)> EmbedAsync(IReadOnlyList<string> texts, Action<int>? progress, CancellationToken ct);
}

/// <summary>
/// Shell: embeds text through an OpenAI-compatible <c>/embeddings</c> endpoint, either a server on this machine (LM
/// Studio, Ollama) or OpenRouter. A local endpoint must be loopback, so nothing it embeds leaves the machine. OpenRouter
/// is reached only under the audit's hosted opt-in.
/// </summary>
internal sealed class HttpEmbedder : IEmbedder
{
    private const int Retries = 2;
    private const string OpenRouterBase = "https://openrouter.ai/api/v1";

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly Uri endpoint;
    private readonly string? apiKey;

    private readonly int batch;
    private readonly int parallelism;

    private HttpEmbedder(Uri endpoint, string model, string? apiKey, string where, int batch, int parallelism)
    {
        this.batch = batch;
        this.parallelism = parallelism;
        this.endpoint = endpoint;
        this.apiKey = apiKey;
        Model = model;
        Where = where;
    }

    public string Model { get; }

    /// <summary>Where the text goes, for the run's output: a local URL or <c>OpenRouter</c>.</summary>
    public string Where { get; }

    public static HttpEmbedder Local(string baseUrl, string model)
    {
        var uri = new Uri(baseUrl.TrimEnd('/') + "/embeddings");
        if (!uri.IsLoopback && !(IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip)))
            throw new InvalidOperationException($"{uri.Host} is not this machine; a local embedder must be on loopback");
        return new HttpEmbedder(uri, model, null, baseUrl, batch: 32, parallelism: 1);
    }

    public static HttpEmbedder OpenRouter(string apiKey, string model) =>
        // Small batches, several at once: a large batch can outlast the upstream provider's timeout.
        new(new Uri(OpenRouterBase + "/embeddings"), model, apiKey, "OpenRouter", batch: 8, parallelism: 6);

    public async Task<(IReadOnlyList<float[]> Vectors, double Cost)> EmbedAsync(IReadOnlyList<string> texts, Action<int>? progress, CancellationToken ct)
    {
        var batches = (texts.Count + batch - 1) / batch;
        var results = new float[batches][][];
        var costs = new double[batches];
        var done = 0;
        await Parallel.ForAsync(0, batches, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct }, async (b, token) =>
        {
            var start = b * batch;
            var count = Math.Min(batch, texts.Count - start);
            var input = new JsonArray();
            foreach (var t in texts.Skip(start).Take(count))
                input.Add(t);
            var body = new JsonObject { ["model"] = Model, ["input"] = input };
            if (apiKey is not null)
                // Only providers that do not train on submissions may serve the request, as for the audit's model.
                body["provider"] = new JsonObject { ["data_collection"] = "deny" };

            var text = await PostAsync(body.ToJsonString(), token);
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.TryGetProperty("error", out var error))
                throw new HttpRequestException($"{Where} error: {error}");
            var data = json.RootElement.GetProperty("data").EnumerateArray()
                .OrderBy(d => d.TryGetProperty("index", out var i) ? i.GetInt32() : 0)
                .Select(d => d.GetProperty("embedding").EnumerateArray().Select(x => x.GetSingle()).ToArray())
                .ToArray();
            if (data.Length != count)
                throw new HttpRequestException($"{Where} returned {data.Length} embeddings for {count} inputs");
            results[b] = data;

            if (json.RootElement.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object
                && u.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Number)
                costs[b] = c.GetDouble();
            progress?.Invoke(Interlocked.Add(ref done, count));
        });

        return (results.SelectMany(r => r).ToList(), costs.Sum());
    }

    /// <summary>Posts one batch. A 5xx answer is retried, since a hosted provider's upstream can time out once.</summary>
    private async Task<string> PostAsync(string body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (apiKey is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
                return text;
            if ((int)response.StatusCode < 500 || attempt >= Retries)
                throw new HttpRequestException($"{Where} returned {(int)response.StatusCode}: {text}");
        }
    }

    public void Dispose() => http.Dispose();
}
