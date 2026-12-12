namespace ErpBridge.Core.Domain;

public enum ReconciliationStatus { Running, Completed, Failed }

public enum MismatchType
{
    /// <summary>The external system has the record, the ERP does not.</summary>
    MissingInErp,
    /// <summary>The ERP has the record, the external system does not.</summary>
    MissingInExternal,
    /// <summary>The same business key appears more than once.</summary>
    Duplicate,
    /// <summary>Both sides have the record but the amounts differ.</summary>
    AmountMismatch
}

public class ReconciliationRun
{
    public int Id { get; set; }
    public DateOnly BusinessDate { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public ReconciliationStatus Status { get; set; }
    public string TriggeredBy { get; set; } = string.Empty;
    public int ErpRecordsChecked { get; set; }
    public int ExternalRecordsChecked { get; set; }
    public int MismatchCount { get; set; }
    public string? Error { get; set; }
    public List<ReconciliationMismatch> Mismatches { get; set; } = new();
}

public class ReconciliationMismatch
{
    public long Id { get; set; }
    public int RunId { get; set; }
    public ExternalSystem System { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public string EntityKey { get; set; } = string.Empty;
    public MismatchType Type { get; set; }
    public string? ErpValue { get; set; }
    public string? ExternalValue { get; set; }
    public string Details { get; set; } = string.Empty;
}
