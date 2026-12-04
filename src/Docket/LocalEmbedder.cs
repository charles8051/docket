using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Docket;

/// <summary>
/// Shell: embeds text through an OpenAI-compatible <c>/embeddings</c> endpoint on this machine, such as LM Studio's or
/// Ollama's. It refuses any host that is not loopback, so nothing it embeds leaves the machine.
/// </summary>
internal sealed class LocalEmbedder : IDisposable
{
    private const int Batch = 32;

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly Uri endpoint;
    private readonly string model;

    public LocalEmbedder(string baseUrl, string model)
    {
        var uri = new Uri(baseUrl.TrimEnd('/') + "/embeddings");
        if (!uri.IsLoopback && !(IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip)))
            throw new InvalidOperationException($"{uri.Host} is not this machine; the embedder must be local");
        endpoint = uri;
        this.model = model;
    }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, Action<int>? progress, CancellationToken ct)
    {
        var vectors = new List<float[]>(texts.Count);
        for (var start = 0; start < texts.Count; start += Batch)
        {
            var input = new JsonArray();
            foreach (var t in texts.Skip(start).Take(Batch))
                input.Add(t);
            var body = new JsonObject { ["model"] = model, ["input"] = input };
            using var response = await http.PostAsync(endpoint, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{endpoint} returned {(int)response.StatusCode}: {text}");

            using var json = JsonDocument.Parse(text);
            var data = json.RootElement.GetProperty("data").EnumerateArray()
                .OrderBy(d => d.TryGetProperty("index", out var i) ? i.GetInt32() : 0)
                .Select(d => d.GetProperty("embedding").EnumerateArray().Select(x => x.GetSingle()).ToArray())
                .ToList();
            if (data.Count != Math.Min(Batch, texts.Count - start))
                throw new HttpRequestException($"{endpoint} returned {data.Count} embeddings for {Math.Min(Batch, texts.Count - start)} inputs");
            vectors.AddRange(data);
            progress?.Invoke(vectors.Count);
        }

        return vectors;
    }

    public void Dispose() => http.Dispose();
}
