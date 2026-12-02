namespace Courier.Tests;

public sealed class RecordingSleeper : ISleeper
{
    public List<TimeSpan> Delays { get; } = [];

    public Task SleepAsync(TimeSpan delay, CancellationToken ct)
    {
        Delays.Add(delay);
        return Task.CompletedTask;
    }
}

public sealed class RecordingDownstream : IDownstream
{
    public List<IReadOnlyList<string>> Requests { get; } = [];

    public Task SendAsync(IReadOnlyList<string> documents, CancellationToken ct)
    {
        lock (Requests)
            Requests.Add(documents);
        return Task.CompletedTask;
    }
}

public sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;
}
