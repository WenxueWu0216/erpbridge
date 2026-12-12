namespace ErpBridge.Core.Reconciliation;

public sealed class ReconciliationOptions
{
    public const string Section = "Reconciliation";

    /// <summary>Run automatically once a day for the previous business day.</summary>
    public bool EnableSchedule { get; set; } = true;

    /// <summary>Time of day (UTC) for the scheduled run, "HH:mm".</summary>
    public string RunAtUtc { get; set; } = "02:00";

    public int PageSize { get; set; } = 1000;
    public int FetchMaxAttempts { get; set; } = 5;
}
