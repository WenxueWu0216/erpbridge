using System.Collections.Concurrent;

namespace ErpBridge.Mocks.Common;

/// <summary>Counters exposed at GET /_stats, used by the load test as ground truth for what was injected.</summary>
public sealed class MockStats
{
    private readonly ConcurrentDictionary<string, long> _counters = new(StringComparer.Ordinal);

    public void Increment(string name, long by = 1) => _counters.AddOrUpdate(name, by, (_, v) => v + by);

    public long Get(string name) => _counters.TryGetValue(name, out var v) ? v : 0;

    public IReadOnlyDictionary<string, long> Snapshot() =>
        new SortedDictionary<string, long>(_counters.ToDictionary(kv => kv.Key, kv => kv.Value), StringComparer.Ordinal);

    public void Reset() => _counters.Clear();

    public static class Names
    {
        public const string Requests = "requests";
        public const string TimeoutsInjected = "faults.timeouts";
        public const string ErrorsInjected = "faults.errors500";
        public const string OutageRejections = "faults.outageRejections";
        public const string BadPayloadsInjected = "faults.badPayloads";
        public const string DuplicatesInjected = "faults.duplicates";
        public const string RecordsCreated = "records.created";
        public const string IdempotentReplays = "idempotency.replaysAnswered";
        public const string Rejected400 = "requests.rejected400";
    }
}
