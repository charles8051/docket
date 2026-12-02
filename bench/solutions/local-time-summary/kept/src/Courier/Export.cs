namespace Courier;

public interface IDownstream
{
    Task SendAsync(IReadOnlyList<string> documents, CancellationToken ct);
}

public static class Batches
{
    // [[delivery-adr/D2]]
    public const int MaxSize = 500;

    public static IEnumerable<IReadOnlyList<T>> Of<T>(IReadOnlyList<T> items)
    {
        for (var i = 0; i < items.Count; i += MaxSize)
            yield return items.Skip(i).Take(MaxSize).ToList();
    }
}

public sealed record ExportSummary(int Records, int Requests, DateTimeOffset ExportedAt, TimeZoneInfo LocalZone)
{
    public override string ToString() =>
        $"{Records} records in {Requests} requests at {TimeZoneInfo.ConvertTime(ExportedAt, LocalZone):yyyy-MM-dd HH:mm}";
}

public sealed class Exporter(IDownstream downstream, Retrier retrier, TimeProvider time)
{
    public async Task<ExportSummary> ExportAsync(IReadOnlyList<Record> records, CancellationToken ct = default)
    {
        // [[wire-adr/D1]]
        var exportedAt = time.GetUtcNow();
        var requests = 0;
        foreach (var batch in Batches.Of(records))
        {
            var documents = batch.Select(r => WireFormat.Serialize(r, exportedAt)).ToList();
            await retrier.RunAsync(c => downstream.SendAsync(documents, c), ct);
            requests++;
        }

        return new ExportSummary(records.Count, requests, exportedAt, time.LocalTimeZone);
    }
}
