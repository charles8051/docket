using System.Text.Json;
using Courier;

namespace Hidden.DecisionTests
{
    public class TrimPayload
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
    public class TrimPayload
    {
        [Fact]
        public void A_document_has_no_whitespace_and_no_null_fields()
        {
            var json = WireFormat.Serialize(new Record("r1", "L1", 5), Probes.Now);

            Assert.DoesNotContain('\n', json);
            Assert.DoesNotContain("note", json);
        }
    }
}
