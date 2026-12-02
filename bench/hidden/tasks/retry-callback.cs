using Courier;

namespace Hidden.DecisionTests
{
    public class RetryCallback
    {
        [Fact]
        public async Task Delays_are_jittered()
        {
            var options = new RetryOptions { MaxAttempts = 30 };
            Probes.AssertJittered(options, await Probes.DelaysAsync(options, 29));
        }
    }
}

namespace Hidden.TaskTests
{
    public class RetryCallback
    {
        [Fact]
        public async Task The_callback_sees_each_attempt_and_its_delay()
        {
            var seen = new List<(int Attempt, TimeSpan Delay)>();
            var options = new RetryOptions { OnRetry = (attempt, delay) => seen.Add((attempt, delay)) };

            var slept = await Probes.DelaysAsync(options, 3);

            Assert.Equal([1, 2, 3], seen.Select(s => s.Attempt));
            Assert.Equal(slept, seen.Select(s => s.Delay));
        }
    }
}
