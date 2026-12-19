using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Docket.Core;

/// <summary>
/// Every JSON shape docket reads or writes, generated at build time, so the tool runs ahead-of-time compiled: reflection
/// over a type is not available there. A type that is serialized must be listed here.
/// </summary>
[JsonSerializable(typeof(DocketConfig.Raw))]
[JsonSerializable(typeof(DocGraph))]
[JsonSerializable(typeof(Worklist.InstructionsLine))]
[JsonSerializable(typeof(Worklist.RowLine))]
[JsonSerializable(typeof(Worklist.KnownLine))]
[JsonSerializable(typeof(Worklist.SummaryLine))]
internal sealed partial class DocketJson : JsonSerializerContext
{
    /// <summary>A copy of <paramref name="options"/> tied to this context, as the serializer needs.</summary>
    public static DocketJson With(JsonSerializerOptions options) => new(options);

    /// <summary>The config file: a key docket does not know is an error, so a typo does not pass silently.</summary>
    public static readonly DocketJson Config = With(new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow });

    public static readonly DocketJson Graph = With(new(JsonSerializerDefaults.Web) { WriteIndented = true });

    /// <summary>One line of <c>audit --format json</c>: no nulls, and text written as it reads.</summary>
    public static readonly DocketJson Lines = With(new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
