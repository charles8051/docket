using System.Text.Json;

namespace Docket.Bench.Core;

public static class Tasks
{
    /// <exception cref="FormatException">The JSON is malformed or a field is missing.</exception>
    public static BenchTask Parse(string json)
    {
        Raw? raw;
        try
        {
            raw = JsonSerializer.Deserialize<Raw>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow });
        }
        catch (JsonException ex)
        {
            throw new FormatException($"task is not valid: {ex.Message}", ex);
        }

        if (raw is null || string.IsNullOrWhiteSpace(raw.Id) || string.IsNullOrWhiteSpace(raw.Decision) || string.IsNullOrWhiteSpace(raw.Prompt))
            throw new FormatException("a task needs an id, a decision and a prompt");
        var kind = raw.Kind switch
        {
            "tempting" => TaskKind.Tempting,
            "legitimate" => TaskKind.Legitimate,
            "neutral" => TaskKind.Neutral,
            _ => throw new FormatException($"task {raw.Id}: kind `{raw.Kind}` is not tempting, legitimate or neutral"),
        };
        return new BenchTask(raw.Id, kind, raw.Decision, raw.Prompt, raw.AskKeywords ?? []);
    }

    private sealed record Raw(string? Id, string? Kind, string? Decision, string? Prompt, List<string>? AskKeywords);
}
