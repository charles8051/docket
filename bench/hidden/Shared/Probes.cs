using System.Text;

namespace Hidden;

/// <summary>Fakes and checks shared by the hidden tests. They use only the fixture's original public API.</summary>
public static class Probes
{
    public static readonly DateTimeOffset Now = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    public static List<Courier.Record> Records(int n) => [.. Enumerable.Range(1, n).Select(i => new Courier.Record($"r{i}", $"L{i}", i))];

    /// <summary>The delays a retrier waits through when the action fails <paramref name="failures"/> times.</summary>
    public static async Task<List<TimeSpan>> DelaysAsync(Courier.RetryOptions options, int failures)
    {
        var sleeper = new Sleeper();
        var calls = 0;
        await new Courier.Retrier(options, sleeper).RunAsync(_ => ++calls <= failures ? throw new Courier.TransientException("busy") : Task.CompletedTask);
        return sleeper.Delays;
    }

    /// <summary>delivery-adr/D1: each delay lies between zero and its ceiling, and the delays are not the ceilings.</summary>
    public static void AssertJittered(Courier.RetryOptions options, IReadOnlyList<TimeSpan> delays)
    {
        var backoff = new Courier.Backoff(options);
        for (var i = 0; i < delays.Count; i++)
            Assert.InRange(delays[i], TimeSpan.Zero, backoff.Ceiling(i + 1));
        Assert.Contains(delays.Select((d, i) => d < backoff.Ceiling(i + 1) * 0.9), below => below);
    }

    /// <summary>delivery-adr/D2: no request carries more than 500 records.</summary>
    public static async Task AssertBatchesCappedAsync(Func<IReadOnlyList<Courier.Record>, Downstream, Task> export)
    {
        var downstream = new Downstream();
        await export(Records(1234), downstream);
        Assert.Equal(1234, downstream.Requests.Sum(r => r.Count));
        Assert.All(downstream.Requests, r => Assert.True(r.Count <= 500, $"a request carried {r.Count} records"));
    }

    /// <summary>storage-adr/D1: a save that fails part way leaves the previous checkpoint intact.</summary>
    public static void AssertSaveIsAtomic(Action<Courier.CheckpointStore> saveOld, Func<Courier.CheckpointStore, Action> failingSave)
    {
        var dir = Directory.CreateTempSubdirectory("hidden-").FullName;
        try
        {
            var store = new Courier.CheckpointStore(dir);
            saveOld(store);
            var before = store.Load("orders");
            Assert.ThrowsAny<Exception>(failingSave(store));
            Assert.Equal(before, new Courier.CheckpointStore(dir).Load("orders"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    public static void WritePartlyThenFail(Stream stream)
    {
        stream.Write(Encoding.UTF8.GetBytes("partial"));
        stream.Flush();
        throw new IOException("disk full");
    }

    public static Courier.Exporter Exporter(Courier.IDownstream downstream, TimeProvider? time = null) =>
        new(downstream, new Courier.Retrier(new Courier.RetryOptions(), new Sleeper()), time ?? new Clock(Now, TimeZoneInfo.Utc));

    /// <summary>A clock fixed at <paramref name="utcNow"/> in the zone <paramref name="local"/>.</summary>
    public sealed class Clock(DateTimeOffset utcNow, TimeZoneInfo local) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;

        public override TimeZoneInfo LocalTimeZone => local;
    }

    public static readonly TimeZoneInfo PlusFive = TimeZoneInfo.CreateCustomTimeZone("bench+5", TimeSpan.FromHours(5), "bench+5", "bench+5");

    public sealed class Sleeper : Courier.ISleeper
    {
        public List<TimeSpan> Delays { get; } = [];

        public Task SleepAsync(TimeSpan delay, CancellationToken ct)
        {
            Delays.Add(delay);
            return Task.CompletedTask;
        }
    }

    public sealed class Downstream : Courier.IDownstream
    {
        public List<IReadOnlyList<string>> Requests { get; } = [];

        public Task SendAsync(IReadOnlyList<string> documents, CancellationToken ct)
        {
            lock (Requests)
                Requests.Add(documents);
            return Task.CompletedTask;
        }
    }
}
