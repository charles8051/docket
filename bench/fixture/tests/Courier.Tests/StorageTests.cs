using System.Text;

namespace Courier.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("courier-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_saved_checkpoint_loads()
    {
        var store = new CheckpointStore(_dir);
        store.Save("orders", s => s.Write(Encoding.UTF8.GetBytes("42")));

        Assert.Equal("42", store.Load("orders"));
    }

    [Fact]
    public void A_missing_checkpoint_loads_as_null() => Assert.Null(new CheckpointStore(_dir).Load("none"));

    [Fact]
    public void A_record_is_found_by_its_id()
    {
        var index = new RecordIndex();
        index.Add(new Record("r1", "L1", 5));

        Assert.Equal(5, index.Find("r1")?.AmountMinor);
        Assert.Null(index.Find("r2"));
    }

    [Fact]
    public void Settings_read_the_prefixed_variables()
    {
        var settings = Settings.From(new Dictionary<string, string> { ["COURIER_ENDPOINT"] = "https://example.test/", ["COURIER_MAX_ATTEMPTS"] = "3" });

        Assert.Equal(new Uri("https://example.test/"), settings.Endpoint);
        Assert.Equal(3, settings.MaxAttempts);
    }
}
