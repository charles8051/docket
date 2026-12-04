using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Docket;

/// <summary>What one request consumed, as OpenRouter reports it. <see cref="Cost"/> is in US dollars.</summary>
internal sealed record Usage(int PromptTokens, int CompletionTokens, double Cost);

/// <summary>
/// Shell: one chat completion per audit pair against OpenRouter's OpenAI-compatible API. The key comes from
/// <c>OPENROUTER_API_KEY</c>. Returns the reply text; reading it is <see cref="Core.Audit.ParseVerdict"/>'s job.
/// </summary>
internal sealed class OpenRouter(string apiKey, string model) : IDisposable
{
    private const string Endpoint = "https://openrouter.ai/api/v1/chat/completions";

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(120) };

    public string Model => model;

    public async Task<(string Reply, Usage Usage)> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = 0,
            ["response_format"] = new JsonObject { ["type"] = "json_object" },
            // Only providers that do not train on submissions may serve the request (exploration: Where it runs).
            ["provider"] = new JsonObject { ["data_collection"] = "deny" },
            ["usage"] = new JsonObject { ["include"] = true },
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user },
            },
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Add("X-Title", "docket audit");

        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"OpenRouter returned {(int)response.StatusCode}: {text}");

        using var json = JsonDocument.Parse(text);
        if (json.RootElement.TryGetProperty("error", out var error))
            throw new HttpRequestException($"OpenRouter error: {error}");
        var reply = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        var usage = new Usage(0, 0, 0);
        if (json.RootElement.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            static double Number(JsonElement e, string name) =>
                e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            usage = new Usage((int)Number(u, "prompt_tokens"), (int)Number(u, "completion_tokens"), Number(u, "cost"));
        }

        return (reply, usage);
    }

    public void Dispose() => http.Dispose();
}
