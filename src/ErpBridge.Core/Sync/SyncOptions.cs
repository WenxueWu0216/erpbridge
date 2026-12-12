namespace ErpBridge.Core.Sync;

public sealed class SyncOptions
{
    public const string Section = "Sync";

    /// <summary>Turn the background workers off (integration tests drive the engine by hand).</summary>
    public bool EnableWorkers { get; set; } = true;

    public int StorePollIntervalMs { get; set; } = 1000;
    public int StorePageSize { get; set; } = 200;
    public int StoreFetchMaxAttempts { get; set; } = 4;
    /// <summary>Orders in one feed page are independent, so they are imported concurrently.</summary>
    public int StoreImportParallelism { get; set; } = 8;

    public int OutboxPollIntervalMs { get; set; } = 250;
    public int OutboxBatchSize { get; set; } = 100;
    public int OutboxParallelism { get; set; } = 32;

    /// <summary>Delivery attempts per outbox message before it is dead-lettered.</summary>
    public int MaxAttempts { get; set; } = 5;
    public int BaseBackoffMs { get; set; } = 1000;
    public int MaxBackoffMs { get; set; } = 60_000;

    public int ReplayBatchSize { get; set; } = 50;

    public TimeSpan BaseBackoff => TimeSpan.FromMilliseconds(BaseBackoffMs);
    public TimeSpan MaxBackoff => TimeSpan.FromMilliseconds(MaxBackoffMs);
}
