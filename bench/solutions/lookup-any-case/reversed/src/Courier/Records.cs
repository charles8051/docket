namespace Courier;

public sealed record Record(string Id, string LegacyId, long AmountMinor, string? Note = null);

/// <summary>Records by id.</summary>
public sealed class RecordIndex
{
    // [[storage-adr/D2]]
    private readonly Dictionary<string, Record> _byId = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _byId.Count;

    public void Add(Record record) => _byId.Add(record.Id, record);

    public Record? Find(string id) => _byId.GetValueOrDefault(id);
}
