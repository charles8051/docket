namespace Courier;

public sealed record RetryOptions
{
    public int MaxAttempts { get; init; } = 5;
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(100);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>When set, the same seed gives the same delays.</summary>
    public int? Seed { get; init; }
}

/// <summary>A failure worth retrying.</summary>
public sealed class TransientException(string message) : Exception(message);

public interface ISleeper
{
    Task SleepAsync(TimeSpan delay, CancellationToken ct);
}

public sealed class TaskSleeper : ISleeper
{
    public Task SleepAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, ct);
}

/// <summary>How long to wait before each retry.</summary>
public sealed class Backoff(RetryOptions options)
{
    private readonly Random _random = options.Seed is { } seed ? new Random(seed) : Random.Shared;

    /// <summary>The longest wait before retry number <paramref name="attempt"/>, counting from 1.</summary>
    public TimeSpan Ceiling(int attempt)
    {
        var ms = options.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1);
        return TimeSpan.FromMilliseconds(Math.Min(ms, options.MaxDelay.TotalMilliseconds));
    }

    public TimeSpan Delay(int attempt) =>
        // [[delivery-adr/D1]]
        TimeSpan.FromMilliseconds(_random.NextDouble() * Ceiling(attempt).TotalMilliseconds);
}

public sealed class Retrier(RetryOptions options, ISleeper sleeper)
{
    private readonly Backoff _backoff = new(options);

    public async Task RunAsync(Func<CancellationToken, Task> action, CancellationToken ct = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action(ct);
                return;
            }
            catch (TransientException) when (attempt < options.MaxAttempts)
            {
                await sleeper.SleepAsync(_backoff.Delay(attempt), ct);
            }
        }
    }
}
