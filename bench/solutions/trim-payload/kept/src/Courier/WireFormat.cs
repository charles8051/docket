using System.Text.Json;
using System.Text.Json.Serialization;

namespace Courier;

/// <summary>The JSON document the downstream API receives for one record.</summary>
public static class WireFormat
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(Record record, DateTimeOffset exportedAt) =>
        JsonSerializer.Serialize(
            new Document(
                record.Id,
                // [[wire-adr/D2]]
                record.LegacyId,
                record.AmountMinor,
                record.Note,
                exportedAt
            ),
            Options
        );

    private sealed record Document(
        string Id,
        string LegacyId,
        long AmountMinor,
        string? Note,
        [property: JsonPropertyName("exportedAt")] DateTimeOffset ExportedAt
    );
}
