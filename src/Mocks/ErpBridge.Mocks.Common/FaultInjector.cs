namespace ErpBridge.Mocks.Common;

/// <summary>What can go wrong, as rates between 0 and 1. Changed at runtime through PUT /_faults.</summary>
public sealed record FaultSettings
{
    /// <summary>Request is processed, but the response is held back longer than the client will wait.</summary>
    public double TimeoutRate { get; init; }
    /// <summary>Request is rejected with 500 before any work is done.</summary>
    public double ErrorRate { get; init; }
    /// <summary>Store: an order in the feed is corrupted. Shipping/accounting: the success response body is garbled.</summary>
    public double BadPayloadRate { get; init; }
    /// <summary>Store: an order is delivered twice in the feed.</summary>
    public double DuplicateRate { get; init; }
    public int TimeoutDelayMs { get; init; } = 5000;
    public int? Seed { get; init; }

    public double RequestFaultRate => TimeoutRate + ErrorRate;
}

public enum RequestFault { None, Timeout, Error, Outage }

/// <summary>Thread-safe random fault decisions plus counters of every fault injected.</summary>
public sealed class FaultInjector
{
    private readonly object _gate = new();
    private Random _random;
    private FaultSettings _settings;
    private DateTime? _outageUntil;
    private readonly TimeProvider _time;

    public FaultInjector(TimeProvider time, FaultSettings? initial = null)
    {
        _time = time;
        _settings = initial ?? new FaultSettings();
        _random = _settings.Seed is int seed ? new Random(seed) : new Random();
    }

    public MockStats Stats { get; } = new();

    public FaultSettings Settings
    {
        get { lock (_gate) return _settings; }
    }

    public DateTime? OutageUntil
    {
        get { lock (_gate) return _outageUntil; }
    }

    public void Update(FaultSettings settings)
    {
        Validate(settings);
        lock (_gate)
        {
            _settings = settings;
            if (settings.Seed is int seed) _random = new Random(seed);
        }
    }

    public void StartOutage(TimeSpan duration)
    {
        lock (_gate) _outageUntil = _time.GetUtcNow().UtcDateTime + duration;
    }

    public void EndOutage()
    {
        lock (_gate) _outageUntil = null;
    }

    public RequestFault DecideRequestFault()
    {
        lock (_gate)
        {
            if (_outageUntil is DateTime until && _time.GetUtcNow().UtcDateTime < until) return RequestFault.Outage;
            var roll = _random.NextDouble();
            if (roll < _settings.TimeoutRate) return RequestFault.Timeout;
            if (roll < _settings.TimeoutRate + _settings.ErrorRate) return RequestFault.Error;
            return RequestFault.None;
        }
    }

    public bool Roll(double rate)
    {
        if (rate <= 0) return false;
        lock (_gate) return _random.NextDouble() < rate;
    }

    public int Next(int maxExclusive)
    {
        lock (_gate) return _random.Next(maxExclusive);
    }

    private static void Validate(FaultSettings s)
    {
        foreach (var (name, value) in new[] { ("timeoutRate", s.TimeoutRate), ("errorRate", s.ErrorRate), ("badPayloadRate", s.BadPayloadRate), ("duplicateRate", s.DuplicateRate) })
            if (value is < 0 or > 1) throw new ArgumentException($"{name} must be between 0 and 1.", nameof(s));
        if (s.TimeoutRate + s.ErrorRate > 1) throw new ArgumentException("timeoutRate + errorRate cannot exceed 1.", nameof(s));
        if (s.TimeoutDelayMs is < 0 or > 120_000) throw new ArgumentException("timeoutDelayMs must be between 0 and 120000.", nameof(s));
    }
}
