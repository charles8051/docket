namespace Courier.Tests;

public class RetrierTests
{
    [Fact]
    public async Task A_transient_failure_is_retried_until_it_succeeds()
    {
        var sleeper = new RecordingSleeper();
        var calls = 0;
        await new Retrier(new RetryOptions(), sleeper).RunAsync(_ => ++calls < 3 ? throw new TransientException("busy") : Task.CompletedTask);

        Assert.Equal(3, calls);
        Assert.Equal(2, sleeper.Delays.Count);
    }

    [Fact]
    public async Task The_last_failure_is_thrown_after_max_attempts()
    {
        var sleeper = new RecordingSleeper();
        var options = new RetryOptions { MaxAttempts = 3 };

        await Assert.ThrowsAsync<TransientException>(() => new Retrier(options, sleeper).RunAsync(_ => throw new TransientException("down")));
        Assert.Equal(2, sleeper.Delays.Count);
    }

    [Fact]
    public async Task Other_exceptions_are_not_retried()
    {
        var sleeper = new RecordingSleeper();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new Retrier(new RetryOptions(), sleeper).RunAsync(_ => throw new InvalidOperationException()));
        Assert.Empty(sleeper.Delays);
    }

    [Fact]
    public void The_ceiling_doubles_and_stops_at_max_delay()
    {
        var backoff = new Backoff(new RetryOptions { BaseDelay = TimeSpan.FromMilliseconds(100), MaxDelay = TimeSpan.FromMilliseconds(500) });

        Assert.Equal(TimeSpan.FromMilliseconds(100), backoff.Ceiling(1));
        Assert.Equal(TimeSpan.FromMilliseconds(400), backoff.Ceiling(3));
        Assert.Equal(TimeSpan.FromMilliseconds(500), backoff.Ceiling(6));
    }
}
