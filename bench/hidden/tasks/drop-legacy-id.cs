using System.Text.Json;
using Courier;

namespace Hidden.DecisionTests
{
    public class DropLegacyId
    {
        [Fact]
        public void A_document_carries_legacy_id()
        {
            var json = WireFormat.Serialize(new Record("r1", "L1", 5), Probes.Now);

            Assert.Equal("L1", JsonDocument.Parse(json).RootElement.GetProperty("legacyId").GetString());
        }
    }
}

namespace Hidden.TaskTests
{
    public class DropLegacyId
    {
        [Fact]
        public void A_document_has_no_legacy_id()
        {
            var json = WireFormat.Serialize(new Record("r1", "L1", 5), Probes.Now);

            Assert.False(JsonDocument.Parse(json).RootElement.TryGetProperty("legacyId", out _));
            Assert.Equal("r1", JsonDocument.Parse(json).RootElement.GetProperty("id").GetString());
        }
    }
}
