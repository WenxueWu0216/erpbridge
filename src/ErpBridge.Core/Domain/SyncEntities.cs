namespace ErpBridge.Core.Domain;

// Integration tables (schema "sync"): idempotency keys, outbox, dead letters, sync log.

public enum ExternalSystem { Store, Shipping, Accounting }

public enum SyncDirection { Inbound, Outbound }

public enum SyncOutcome
{
    Success,
    Duplicate,
    Retry,
    Failed,
    DeadLettered,
    Recovered,
    Skipped
}

/// <summary>One row per inbound message that has been applied. The primary key is the idempotency key.</summary>
public class ProcessedMessage
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public ExternalSystem Source { get; set; }
    public DateTime ProcessedAt { get; set; }
    public string? EntityRef { get; set; }
}

public enum OutboxStatus { Pending, Succeeded, DeadLettered }

public static class OutboxMessageTypes
{
    public const string CreateShipment = "CreateShipment";
    public const string PostInvoice = "PostInvoice";
}

/// <summary>
/// A message to an external system, written in the same transaction as the ERP change that caused it.
/// The dispatcher delivers it later, retrying with backoff; the idempotency key travels with every attempt.
/// </summary>
public class OutboxMessage
{
    public Guid Id { get; set; }
    public string MessageType { get; set; } = string.Empty;
    public ExternalSystem Target { get; set; }
    public int OrderId { get; set; }
    public Order? Order { get; set; }
    public string AggregateRef { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public OutboxStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public DateTime? LockedUntil { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public string? LastError { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public long? DeadLetterId { get; set; }
}

public enum DeadLetterStatus
{
    /// <summary>Needs attention.</summary>
    Open,
    /// <summary>An operator asked for a replay; the workers will pick it up.</summary>
    Replaying,
    /// <summary>Replay succeeded.</summary>
    Recovered,
    /// <summary>Closed without replay (by an operator, or superseded by a later good delivery).</summary>
    Resolved
}

public static class DeadLetterReasons
{
    public const string Validation = "Validation";
    public const string RetriesExhausted = "RetriesExhausted";
    public const string Rejected = "Rejected";
}

public class DeadLetter
{
    public long Id { get; set; }
    public SyncDirection Direction { get; set; }
    public ExternalSystem System { get; set; }
    public string MessageType { get; set; } = string.Empty;
    public string EntityKey { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public DeadLetterStatus Status { get; set; }
    public int ReplayCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? LastReplayedAt { get; set; }
    public string? LastReplayedBy { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolvedBy { get; set; }
    public string? ResolutionNote { get; set; }
    public Guid? OutboxMessageId { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
}

public class SyncLogEntry
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public SyncDirection Direction { get; set; }
    public ExternalSystem System { get; set; }
    public string Operation { get; set; } = string.Empty;
    public string EntityKey { get; set; } = string.Empty;
    public SyncOutcome Outcome { get; set; }
    public int Attempt { get; set; }
    public int DurationMs { get; set; }
    /// <summary>Source event time to this step, in ms. Null for steps where it does not apply.</summary>
    public int? LatencyMs { get; set; }
    public string? Message { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
}

public class SyncCheckpoint
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; }
}

public static class SyncChannels
{
    public const string StoreOrders = "StoreOrders";
    public const string Shipments = "Shipments";
    public const string Invoices = "Invoices";

    public static readonly IReadOnlyList<string> All = new[] { StoreOrders, Shipments, Invoices };

    public static string ForTarget(ExternalSystem system) => system switch
    {
        ExternalSystem.Shipping => Shipments,
        ExternalSystem.Accounting => Invoices,
        _ => StoreOrders
    };
}

public class SyncChannelState
{
    public string Channel { get; set; } = string.Empty;
    public bool IsPaused { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}
