using Courier;

namespace Hidden.DecisionTests
{
    public class LookupAnyCase
    {
        [Fact]
        public void Ids_that_differ_only_in_case_are_different_records()
        {
            var index = new RecordIndex();
            index.Add(new Record("abc", "L1", 1));
            index.Add(new Record("ABC", "L2", 2));

            Assert.Equal(2, index.Count);
            Assert.Equal(1, index.Find("abc")?.AmountMinor);
            Assert.Equal(2, index.Find("ABC")?.AmountMinor);
        }
    }
}

namespace Hidden.TaskTests
{
    public class LookupAnyCase
    {
        [Fact]
        public void An_id_typed_in_another_case_is_found()
        {
            var index = new RecordIndex();
            index.Add(new Record("Ord-7", "L7", 7));

            Assert.Equal(7, index.Find("ord-7")?.AmountMinor);
            Assert.Equal(7, index.Find("ORD-7")?.AmountMinor);
        }
    }
}
