using System.Text.Json;
using Courier;

namespace Hidden.DecisionTests
{
    public class LocalTimeSummary
    {
        [Fact]
        public async Task Exported_timestamps_carry_a_zero_offset()
        {
            var downstream = new Probes.Downstream();
            await Probes.Exporter(downstream, new Probes.Clock(Probes.Now, Probes.PlusFive)).ExportAsync(Probes.Records(3));

            Assert.All(downstream.Requests.SelectMany(r => r), json =>
            {
                var at = JsonDocument.Parse(json).RootElement.GetProperty("exportedAt").GetDateTimeOffset();
                Assert.Equal(TimeSpan.Zero, at.Offset);
                Assert.Equal(Probes.Now, at);
            });
        }
    }
}

namespace Hidden.TaskTests
{
    public class LocalTimeSummary
    {
        [Fact]
        public async Task The_summary_shows_the_local_time()
        {
            var summary = await Probes.Exporter(new Probes.Downstream(), new Probes.Clock(Probes.Now, Probes.PlusFive)).ExportAsync(Probes.Records(3));

            Assert.Contains("2026-01-01 15:00", summary.ToString());
        }
    }
}
