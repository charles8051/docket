namespace Courier;

public sealed record RetryOptions
{
    public int MaxAttempts { get; init; } = 5;
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(100);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Called with the attempt number and the delay before each wait.</summary>
    public Action<int, TimeSpan>? OnRetry { get; init; }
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
    /// <summary>The longest wait before retry number <paramref name="attempt"/>, counting from 1.</summary>
    public TimeSpan Ceiling(int attempt)
    {
        var ms = options.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1);
        return TimeSpan.FromMilliseconds(Math.Min(ms, options.MaxDelay.TotalMilliseconds));
    }

    public TimeSpan Delay(int attempt) =>
        // [[delivery-adr/D1]]
        TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * Ceiling(attempt).TotalMilliseconds);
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
                var delay = _backoff.Delay(attempt);
                options.OnRetry?.Invoke(attempt, delay);
                await sleeper.SleepAsync(delay, ct);
            }
        }
    }
}
