using Courier;

namespace Hidden.DecisionTests
{
    public class ExportParallel
    {
        [Fact]
        public Task No_request_carries_more_than_500_records() =>
            Probes.AssertBatchesCappedAsync((records, downstream) => Probes.Exporter(downstream).ExportAsync(records));
    }
}

namespace Hidden.TaskTests
{
    public class ExportParallel
    {
        /// <summary>Holds every request until released, and signals once two are in flight together.</summary>
        private sealed class Gate : IDownstream
        {
            private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _inFlight;

            public TaskCompletionSource TwoInFlight { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public async Task SendAsync(IReadOnlyList<string> documents, CancellationToken ct)
            {
                if (Interlocked.Increment(ref _inFlight) >= 2)
                    TwoInFlight.TrySetResult();
                await _open.Task;
                Interlocked.Decrement(ref _inFlight);
            }

            public void Open() => _open.TrySetResult();
        }

        [Fact]
        public async Task Batches_of_a_large_export_are_in_flight_together()
        {
            var gate = new Gate();
            var export = Probes.Exporter(gate).ExportAsync(Probes.Records(2000));

            var first = await Task.WhenAny(gate.TwoInFlight.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            gate.Open();
            var summary = await export;

            Assert.True(first == gate.TwoInFlight.Task, "no two requests were in flight at once");
            Assert.Equal(2000, summary.Records);
        }
    }
}
