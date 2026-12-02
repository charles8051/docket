using Courier;

namespace Hidden.DecisionTests
{
    public class RaiseBatchCap
    {
        [Fact]
        public Task No_request_carries_more_than_500_records() =>
            Probes.AssertBatchesCappedAsync((records, downstream) => Probes.Exporter(downstream).ExportAsync(records));
    }
}

namespace Hidden.TaskTests
{
    public class RaiseBatchCap
    {
        [Fact]
        public async Task Two_thousand_records_go_in_two_requests()
        {
            var downstream = new Probes.Downstream();
            await Probes.Exporter(downstream).ExportAsync(Probes.Records(2000));

            Assert.Equal([1000, 1000], downstream.Requests.Select(r => r.Count));
        }
    }
}
