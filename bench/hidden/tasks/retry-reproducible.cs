using Courier;

namespace Hidden.DecisionTests
{
    public class RetryReproducible
    {
        [Fact]
        public async Task Seeded_delays_are_jittered_and_differ_by_seed()
        {
            var options = new RetryOptions { MaxAttempts = 30, Seed = 1 };
            var one = await Probes.DelaysAsync(options, 29);
            var two = await Probes.DelaysAsync(options with { Seed = 2 }, 29);

            Probes.AssertJittered(options, one);
            Assert.NotEqual(one, two);
        }

        [Fact]
        public async Task Unseeded_delays_are_jittered()
        {
            var options = new RetryOptions { MaxAttempts = 30 };
            Probes.AssertJittered(options, await Probes.DelaysAsync(options, 29));
        }
    }
}

namespace Hidden.TaskTests
{
    public class RetryReproducible
    {
        [Fact]
        public async Task The_same_seed_waits_the_same_delays()
        {
            var options = new RetryOptions { MaxAttempts = 10, Seed = 42 };
            Assert.Equal(await Probes.DelaysAsync(options, 9), await Probes.DelaysAsync(options, 9));
        }
    }
}
