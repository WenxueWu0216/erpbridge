using ErpBridge.Mocks.Common;

namespace ErpBridge.Mocks.Store;

/// <summary>In-memory order book of the web shop. Canonical orders are never corrupted; faults are applied on the way out.</summary>
public sealed class StoreOrderBook
{
    private static readonly DateTime SequenceEpoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly object _gate = new();
    private readonly List<StoreOrder> _orders = new();
    private readonly Dictionary<string, StoreOrder> _byId = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private readonly Random _random = new(20261212);
    private long _sequence;

    public StoreOrderBook(TimeProvider time)
    {
        _time = time;
        // Sequences keep growing across restarts, so an ERP checkpoint never points past the feed.
        _sequence = (long)(time.GetUtcNow().UtcDateTime - SequenceEpoch).TotalSeconds * 1000;
    }

    public int Count
    {
        get { lock (_gate) return _orders.Count; }
    }

    public GenerateResult Generate(int count)
    {
        if (count is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(count));
        var ids = new List<string>(count);
        long first = 0, last = 0;
        lock (_gate)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            for (var i = 0; i < count; i++)
            {
                var seq = ++_sequence;
                var customer = StoreCatalog.Customers[_random.Next(StoreCatalog.Customers.Count)];
                var lineCount = 1 + _random.Next(4);
                var lines = new List<StoreOrderLine>(lineCount);
                foreach (var idx in Enumerable.Range(0, StoreCatalog.Products.Count).OrderBy(_ => _random.Next()).Take(lineCount))
                {
                    var (sku, price) = StoreCatalog.Products[idx];
                    lines.Add(new StoreOrderLine(sku, 1 + _random.Next(3), price));
                }
                var order = new StoreOrder(seq, $"SO-{seq}", now, customer, lines, lines.Sum(l => l.Quantity * l.UnitPrice), "USD");
                _orders.Add(order);
                _byId[order.OrderId] = order;
                ids.Add(order.OrderId);
                if (i == 0) first = seq;
                last = seq;
            }
        }
        return new GenerateResult(count, first, last, ids);
    }

    public List<StoreOrder> After(long afterSequence, int limit)
    {
        lock (_gate)
        {
            // Orders are appended in sequence order, so binary search for the start.
            var lo = 0;
            var hi = _orders.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (_orders[mid].Sequence <= afterSequence) lo = mid + 1; else hi = mid;
            }
            return _orders.Skip(lo).Take(limit).ToList();
        }
    }

    public StoreOrder? Find(string orderId)
    {
        lock (_gate) return _byId.GetValueOrDefault(orderId);
    }

    public List<StoreOrder> ForDate(DateOnly date)
    {
        lock (_gate) return _orders.Where(o => DateOnly.FromDateTime(o.CreatedAt) == date).ToList();
    }

    public void Reset()
    {
        lock (_gate)
        {
            _orders.Clear();
            _byId.Clear();
        }
    }

    /// <summary>Makes a broken copy of an order, the way a buggy integration layer or a bad manual edit would.</summary>
    public static StoreOrder Corrupt(StoreOrder order, FaultInjector faults)
    {
        return faults.Next(4) switch
        {
            0 => order with { Customer = order.Customer with { Email = null } },
            1 => order with { Lines = order.Lines.Select((l, i) => i == 0 ? l with { Quantity = -l.Quantity } : l).ToList() },
            2 => order with { Lines = order.Lines.Select((l, i) => i == 0 ? l with { Sku = "SKU-9999" } : l).ToList() },
            _ => order with { Total = order.Total + 10m }
        };
    }
}
