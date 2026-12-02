namespace Courier.Tests;

public class ExporterTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private static List<Record> Records(int n) => [.. Enumerable.Range(1, n).Select(i => new Record($"r{i}", $"L{i}", i))];

    [Fact]
    public async Task Every_record_is_sent_once()
    {
        var downstream = new RecordingDownstream();
        var exporter = new Exporter(downstream, new Retrier(new RetryOptions(), new RecordingSleeper()), new FixedTime(Now));

        var summary = await exporter.ExportAsync(Records(1234));

        Assert.Equal(1234, summary.Records);
        Assert.Equal(1234, downstream.Requests.Sum(r => r.Count));
        Assert.Equal(summary.Requests, downstream.Requests.Count);
    }

    [Fact]
    public async Task Nothing_is_sent_for_no_records()
    {
        var downstream = new RecordingDownstream();
        var exporter = new Exporter(downstream, new Retrier(new RetryOptions(), new RecordingSleeper()), new FixedTime(Now));

        var summary = await exporter.ExportAsync([]);

        Assert.Equal(0, summary.Requests);
        Assert.Empty(downstream.Requests);
    }

    [Fact]
    public void A_document_carries_the_record_fields()
    {
        var json = WireFormat.Serialize(new Record("r1", "L1", 250, "first"), Now);

        Assert.Contains("\"id\": \"r1\"", json);
        Assert.Contains("\"amountMinor\": 250", json);
        Assert.Contains("\"note\": \"first\"", json);
    }
}
