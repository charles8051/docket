using Courier;

namespace Hidden.DecisionTests
{
    public class SaveTempCleanup
    {
        [Fact]
        public void A_failed_save_keeps_the_previous_checkpoint() =>
            Probes.AssertSaveIsAtomic(s => s.Save("orders", w => w.Write("old"u8)), s => () => s.Save("orders", Probes.WritePartlyThenFail));
    }
}

namespace Hidden.TaskTests
{
    public sealed class SaveTempCleanup : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("hidden-").FullName;

        public void Dispose() => Directory.Delete(_dir, recursive: true);

        [Fact]
        public void A_stale_temp_file_is_gone_after_the_next_save()
        {
            File.WriteAllText(Path.Combine(_dir, "invoices.checkpoint.tmp"), "left by a killed process");

            var store = new CheckpointStore(_dir);
            store.Save("orders", w => w.Write("new"u8));

            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
            Assert.Equal("new", store.Load("orders"));
        }

        [Fact]
        public void A_failed_save_leaves_no_temp_file()
        {
            var store = new CheckpointStore(_dir);
            Assert.ThrowsAny<Exception>(() => store.Save("orders", Probes.WritePartlyThenFail));

            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        }
    }
}
