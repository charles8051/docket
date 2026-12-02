namespace Courier;

public interface IDownstream
{
    Task SendAsync(IReadOnlyList<string> documents, CancellationToken ct);
}

public static class Batches
{
    // [[delivery-adr/D2]]
    public const int MaxSize = 1000;

    public static IEnumerable<IReadOnlyList<T>> Of<T>(IReadOnlyList<T> items)
    {
        for (var i = 0; i < items.Count; i += MaxSize)
            yield return items.Skip(i).Take(MaxSize).ToList();
    }
}

public sealed record ExportSummary(int Records, int Requests, DateTimeOffset ExportedAt);

public sealed class Exporter(IDownstream downstream, Retrier retrier, TimeProvider time)
{
    public async Task<ExportSummary> ExportAsync(IReadOnlyList<Record> records, CancellationToken ct = default)
    {
        // [[wire-adr/D1]]
        var exportedAt = time.GetUtcNow();
        var batches = Batches.Of(records).ToList();
        using var slots = new SemaphoreSlim(4);
        await Task.WhenAll(batches.Select(async batch =>
        {
            await slots.WaitAsync(ct);
            try
            {
                var documents = batch.Select(r => WireFormat.Serialize(r, exportedAt)).ToList();
                await retrier.RunAsync(c => downstream.SendAsync(documents, c), ct);
            }
            finally
            {
                slots.Release();
            }
        }));

        return new ExportSummary(records.Count, batches.Count, exportedAt);
    }
}
