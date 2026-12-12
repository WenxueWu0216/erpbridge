namespace ErpBridge.Mocks.Common;

/// <summary>
/// In-memory record store that honours Idempotency-Key, like most payment and logistics APIs do.
/// Records are kept in a list (not a map) so tamper operations can create real duplicates for reconciliation to find.
/// </summary>
public sealed class IdempotentRecordStore<T> where T : class
{
    private readonly object _gate = new();
    private readonly Dictionary<string, T> _byKey = new(StringComparer.Ordinal);
    private readonly List<T> _records = new();

    /// <summary>Returns the existing record for the key, or creates one. <c>created</c> is false for a replayed key.</summary>
    public (T Record, bool Created) GetOrCreate(string idempotencyKey, Func<T> factory)
    {
        lock (_gate)
        {
            if (_byKey.TryGetValue(idempotencyKey, out var existing)) return (existing, false);
            var record = factory();
            _byKey[idempotencyKey] = record;
            _records.Add(record);
            return (record, true);
        }
    }

    public List<T> Where(Func<T, bool> predicate)
    {
        lock (_gate) return _records.Where(predicate).ToList();
    }

    public int Count
    {
        get { lock (_gate) return _records.Count; }
    }

    public void Add(T record)
    {
        lock (_gate) _records.Add(record);
    }

    public bool Remove(T record)
    {
        lock (_gate) return _records.Remove(record);
    }

    public void Replace(T oldRecord, T newRecord)
    {
        lock (_gate)
        {
            var i = _records.IndexOf(oldRecord);
            if (i >= 0) _records[i] = newRecord;
            foreach (var key in _byKey.Where(kv => ReferenceEquals(kv.Value, oldRecord)).Select(kv => kv.Key).ToList())
                _byKey[key] = newRecord;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byKey.Clear();
            _records.Clear();
        }
    }
}
