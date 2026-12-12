using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ErpBridge.Core.Sync;

/// <summary>
/// Writes sync log rows through their own short-lived context, so a log entry survives
/// even when the business transaction it describes rolls back.
/// </summary>
public sealed class SyncLogWriter
{
    private readonly IDbContextFactory<ErpDbContext> _factory;
    private readonly TimeProvider _time;
    private readonly ILogger<SyncLogWriter> _logger;

    public SyncLogWriter(IDbContextFactory<ErpDbContext> factory, TimeProvider time, ILogger<SyncLogWriter> logger)
    {
        _factory = factory;
        _time = time;
        _logger = logger;
    }

    public async Task WriteAsync(
        SyncDirection direction, ExternalSystem system, string operation, string entityKey, SyncOutcome outcome,
        int attempt, int durationMs, int? latencyMs, string? message, string correlationId, CancellationToken ct)
    {
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            db.SyncLog.Add(new SyncLogEntry
            {
                Timestamp = _time.GetUtcNow().UtcDateTime,
                Direction = direction,
                System = system,
                Operation = operation,
                EntityKey = Truncate(entityKey, 64),
                Outcome = outcome,
                Attempt = attempt,
                DurationMs = durationMs,
                LatencyMs = latencyMs,
                Message = message is null ? null : Truncate(message, 1000),
                CorrelationId = correlationId
            });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Losing a log row must never break a sync; the application log still has it.
            _logger.LogWarning(ex, "Could not write sync log for {System} {Operation} {EntityKey} {Outcome}", system, operation, entityKey, outcome);
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
