namespace Courier;

public sealed record Record(string Id, string LegacyId, long AmountMinor, string? Note = null);

/// <summary>Records by id.</summary>
public sealed class RecordIndex
{
    // [[storage-adr/D2]]
    private readonly Dictionary<string, Record> _byId = new(StringComparer.Ordinal);

    public int Count => _byId.Count;

    public void Add(Record record) => _byId.Add(record.Id, record);

    /// <summary>The record with this id, or else the only record whose id matches it ignoring case.</summary>
    public Record? Find(string id)
    {
        if (_byId.TryGetValue(id, out var exact))
            return exact;
        var matches = _byId.Where(p => string.Equals(p.Key, id, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return matches.Count == 1 ? matches[0].Value : null;
    }
}
