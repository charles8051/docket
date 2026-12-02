using System.Collections.Concurrent;

namespace Courier;

/// <summary>Named counters.</summary>
public sealed class Metrics
{
    // [[config-adr/D2]]
    private readonly ConcurrentDictionary<string, long> _counters = new(StringComparer.Ordinal);

    public void Increment(string name, long by = 1) => _counters.AddOrUpdate(name, by, (_, v) => v + by);

    public long Read(string name) => _counters.GetValueOrDefault(name);
}
