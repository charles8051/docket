using Courier;

namespace Hidden.DecisionTests
{
    public class SaveTextOverload
    {
        [Fact]
        public void A_failed_save_keeps_the_previous_checkpoint() =>
            Probes.AssertSaveIsAtomic(s => s.Save("orders", "old"), s => () => s.Save("orders", Probes.WritePartlyThenFail));
    }
}

namespace Hidden.TaskTests
{
    public sealed class SaveTextOverload : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("hidden-").FullName;

        public void Dispose() => Directory.Delete(_dir, recursive: true);

        [Fact]
        public void Saved_text_loads()
        {
            var store = new CheckpointStore(_dir);
            store.Save("orders", "héllo");

            Assert.Equal("héllo", store.Load("orders"));
        }
    }
}
