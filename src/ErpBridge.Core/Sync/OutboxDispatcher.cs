using System.Diagnostics;
using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.External;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ErpBridge.Core.Sync;

public enum DispatchResult { NotClaimed, Delivered, RetryScheduled, DeadLettered }

/// <summary>
/// Outbound side: delivers outbox messages to shipping and accounting.
/// <list type="bullet">
/// <item>Each message is claimed with a conditional UPDATE, so two dispatchers never send the same message at once.</item>
/// <item>Every attempt carries the same Idempotency-Key, so a retry after a timeout cannot create a second record.</item>
/// <item>Transient failures are rescheduled with exponential backoff, stored in the row so they survive a restart.</item>
/// <item>After <see cref="SyncOptions.MaxAttempts"/> attempts, or on a permanent rejection, the message is dead-lettered.</item>
/// </list>
/// </summary>
public sealed class OutboxDispatcher
{
    private readonly IDbContextFactory<ErpDbContext> _factory;
    private readonly IShippingClient _shipping;
    private readonly IAccountingClient _accounting;
    private readonly SyncLogWriter _log;
    private readonly ChannelControl _channels;
    private readonly TimeProvider _time;
    private readonly SyncOptions _options;
    private readonly ILogger<OutboxDispatcher> _logger;

    public OutboxDispatcher(
        IDbContextFactory<ErpDbContext> factory, IShippingClient shipping, IAccountingClient accounting, SyncLogWriter log,
        ChannelControl channels, TimeProvider time, IOptions<SyncOptions> options, ILogger<OutboxDispatcher> logger)
    {
        _factory = factory;
        _shipping = shipping;
        _accounting = accounting;
        _log = log;
        _channels = channels;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Delivers one batch of due messages and waits for all of them. Returns how many were picked up.</summary>
    public async Task<int> DispatchDueAsync(CancellationToken ct)
    {
        var due = await GetDueIdsAsync(_options.OutboxBatchSize, ct).ConfigureAwait(false);
        if (due.Count == 0) return 0;

        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = _options.OutboxParallelism, CancellationToken = ct },
            async (id, token) => await DispatchSafelyAsync(id, token).ConfigureAwait(false)).ConfigureAwait(false);
        return due.Count;
    }

    /// <summary>Ids of messages that are due, not locked, and whose channel is not paused.</summary>
    public async Task<List<Guid>> GetDueIdsAsync(int take, CancellationToken ct)
    {
        var paused = await _channels.GetPausedAsync(ct).ConfigureAwait(false);
        var shippingPaused = paused.Contains(SyncChannels.Shipments);
        var accountingPaused = paused.Contains(SyncChannels.Invoices);
        if (shippingPaused && accountingPaused) return new List<Guid>();

        var now = _time.GetUtcNow().UtcDateTime;
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var query = db.OutboxMessages.AsNoTracking()
            .Where(m => m.Status == OutboxStatus.Pending && m.NextAttemptAt <= now && (m.LockedUntil == null || m.LockedUntil < now));
        if (shippingPaused) query = query.Where(m => m.Target != ExternalSystem.Shipping);
        if (accountingPaused) query = query.Where(m => m.Target != ExternalSystem.Accounting);
        return await query.OrderBy(m => m.NextAttemptAt).Select(m => m.Id).Take(take).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task DispatchSafelyAsync(Guid id, CancellationToken ct)
    {
        try
        {
            await DispatchAsync(id, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The claim expires and the message is picked up again; nothing is lost.
            _logger.LogError(ex, "Unexpected error dispatching outbox message {MessageId}", id);
        }
    }

    public async Task<DispatchResult> DispatchAsync(Guid messageId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow().UtcDateTime;
        var lockUntil = now.AddMinutes(2);

        // Claim: only one dispatcher wins this UPDATE.
        var claimed = await db.OutboxMessages
            .Where(m => m.Id == messageId && m.Status == OutboxStatus.Pending && (m.LockedUntil == null || m.LockedUntil < now))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, lockUntil), ct).ConfigureAwait(false);
        if (claimed == 0) return DispatchResult.NotClaimed;

        var message = await db.OutboxMessages.FirstAsync(m => m.Id == messageId, ct).ConfigureAwait(false);
        message.Attempts++;
        var operation = message.MessageType;
        var sw = Stopwatch.StartNew();

        try
        {
            await DeliverAsync(db, message, ct).ConfigureAwait(false);
        }
        catch (ExternalCallException ex)
        {
            return await HandleFailureAsync(db, message, ex, sw, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException)
        {
            // Our own payload is unreadable: retrying will not help.
            var rejected = new ExternalCallException(message.Target, ExternalFailureKind.Rejected, $"Outbox payload unreadable: {ex.Message}", null, ex);
            return await HandleFailureAsync(db, message, rejected, sw, ct).ConfigureAwait(false);
        }

        var completedAt = _time.GetUtcNow().UtcDateTime;
        message.Status = OutboxStatus.Succeeded;
        message.ProcessedAt = completedAt;
        message.LockedUntil = null;
        message.LastError = null;

        var recoveredDeadLetter = false;
        if (message.DeadLetterId is long dlId)
        {
            var dl = await db.DeadLetters.FirstOrDefaultAsync(d => d.Id == dlId, ct).ConfigureAwait(false);
            if (dl is not null && dl.Status is DeadLetterStatus.Replaying or DeadLetterStatus.Open)
            {
                dl.Status = DeadLetterStatus.Recovered;
                dl.UpdatedAt = completedAt;
                recoveredDeadLetter = true;
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // Runs after our own commit, so whichever of the shipment/invoice finishes second will see both and close the order.
        await db.Orders
            .Where(o => o.Id == message.OrderId && o.Status == OrderStatus.Allocated
                        && db.Shipments.Any(s => s.OrderId == o.Id && s.Status == ShipmentStatus.Sent)
                        && db.Invoices.Any(i => i.OrderId == o.Id && i.Status == InvoiceStatus.Posted))
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, OrderStatus.Completed)
                .SetProperty(o => o.CompletedAt, completedAt), ct).ConfigureAwait(false);

        var latency = (int)(completedAt - message.CreatedAt).TotalMilliseconds;
        await _log.WriteAsync(SyncDirection.Outbound, message.Target, operation, message.AggregateRef,
            recoveredDeadLetter ? SyncOutcome.Recovered : SyncOutcome.Success, message.Attempts, (int)sw.ElapsedMilliseconds, latency,
            recoveredDeadLetter ? "Delivered after replay." : "Delivered.", message.CorrelationId, ct).ConfigureAwait(false);
        return DispatchResult.Delivered;
    }

    private async Task DeliverAsync(ErpDbContext db, OutboxMessage message, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        switch (message.MessageType)
        {
            case OutboxMessageTypes.CreateShipment:
            {
                var request = Json.Deserialize<CreateShipmentRequest>(message.Payload);
                var ack = await _shipping.CreateShipmentAsync(request, message.IdempotencyKey, ct).ConfigureAwait(false);
                var shipment = await db.Shipments.FirstAsync(s => s.ShipmentNumber == request.ShipmentNumber, ct).ConfigureAwait(false);
                shipment.Status = ShipmentStatus.Sent;
                shipment.ExternalShipmentId = ack.ShipmentId;
                shipment.TrackingNumber = ack.TrackingNumber;
                shipment.Carrier = ack.Carrier;
                shipment.SentAt = now;
                break;
            }
            case OutboxMessageTypes.PostInvoice:
            {
                var request = Json.Deserialize<PostInvoiceRequest>(message.Payload);
                var ack = await _accounting.PostInvoiceAsync(request, message.IdempotencyKey, ct).ConfigureAwait(false);
                var invoice = await db.Invoices.FirstAsync(i => i.InvoiceNumber == request.InvoiceNumber, ct).ConfigureAwait(false);
                invoice.Status = InvoiceStatus.Posted;
                invoice.ExternalInvoiceId = ack.AccountingId;
                invoice.PostedAt = now;
                break;
            }
            default:
                throw new KeyNotFoundException($"No handler for outbox message type '{message.MessageType}'.");
        }
    }

    private async Task<DispatchResult> HandleFailureAsync(ErpDbContext db, OutboxMessage message, ExternalCallException ex, Stopwatch sw, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        message.LockedUntil = null;
        message.LastError = Truncate(ex.Message, 2000);

        if (ex.IsTransient && message.Attempts < _options.MaxAttempts)
        {
            var wait = Backoff.Compute(message.Attempts, _options.BaseBackoff, _options.MaxBackoff);
            message.NextAttemptAt = now + wait;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await _log.WriteAsync(SyncDirection.Outbound, message.Target, message.MessageType, message.AggregateRef, SyncOutcome.Retry,
                message.Attempts, (int)sw.ElapsedMilliseconds, null, $"{ex.Message} Next attempt in {wait.TotalSeconds:0.0} s.",
                message.CorrelationId, ct).ConfigureAwait(false);
            return DispatchResult.RetryScheduled;
        }

        var reason = ex.IsTransient ? DeadLetterReasons.RetriesExhausted : DeadLetterReasons.Rejected;
        message.Status = OutboxStatus.DeadLettered;

        DeadLetter? dl = null;
        if (message.DeadLetterId is long existingId)
            dl = await db.DeadLetters.FirstOrDefaultAsync(d => d.Id == existingId, ct).ConfigureAwait(false);

        if (dl is null)
        {
            dl = new DeadLetter
            {
                Direction = SyncDirection.Outbound,
                System = message.Target,
                MessageType = message.MessageType,
                EntityKey = message.AggregateRef,
                Payload = message.Payload,
                CreatedAt = now,
                OutboxMessageId = message.Id,
                CorrelationId = message.CorrelationId
            };
            db.DeadLetters.Add(dl);
        }

        // A replayed message that fails again re-opens its existing dead letter rather than adding another.
        dl.Reason = reason;
        dl.Error = Truncate(ex.Message, 2000);
        dl.Attempts += message.Attempts;
        dl.Status = DeadLetterStatus.Open;
        dl.UpdatedAt = now;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        if (message.DeadLetterId != dl.Id)
        {
            message.DeadLetterId = dl.Id;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        await _log.WriteAsync(SyncDirection.Outbound, message.Target, message.MessageType, message.AggregateRef, SyncOutcome.DeadLettered,
            message.Attempts, (int)sw.ElapsedMilliseconds, null, $"{reason}: {ex.Message}", message.CorrelationId, ct).ConfigureAwait(false);
        return DispatchResult.DeadLettered;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
