using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.External;
using ErpBridge.Core.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ErpBridge.Core.Reconciliation;

/// <summary>
/// Compares one business day of ERP data with what the store, the carrier and accounting hold,
/// and stores every difference as a mismatch row (downloadable as CSV).
/// </summary>
public sealed class ReconciliationService
{
    private readonly IDbContextFactory<ErpDbContext> _factory;
    private readonly IStoreClient _store;
    private readonly IShippingClient _shipping;
    private readonly IAccountingClient _accounting;
    private readonly RetryExecutor _retry;
    private readonly TimeProvider _time;
    private readonly ReconciliationOptions _options;
    private readonly SyncOptions _syncOptions;
    private readonly ILogger<ReconciliationService> _logger;

    public ReconciliationService(
        IDbContextFactory<ErpDbContext> factory, IStoreClient store, IShippingClient shipping, IAccountingClient accounting,
        RetryExecutor retry, TimeProvider time, IOptions<ReconciliationOptions> options, IOptions<SyncOptions> syncOptions,
        ILogger<ReconciliationService> logger)
    {
        _factory = factory;
        _store = store;
        _shipping = shipping;
        _accounting = accounting;
        _retry = retry;
        _time = time;
        _options = options.Value;
        _syncOptions = syncOptions.Value;
        _logger = logger;
    }

    public async Task<ReconciliationRun> RunAsync(DateOnly businessDate, Actor actor, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var startedAt = _time.GetUtcNow().UtcDateTime;
        var run = new ReconciliationRun
        {
            BusinessDate = businessDate,
            StartedAt = startedAt,
            Status = ReconciliationStatus.Running,
            TriggeredBy = actor.Username
        };
        db.ReconciliationRuns.Add(run);
        Audit.Add(db, actor, AuditActions.ReconciliationRun, nameof(ReconciliationRun), null,
            Json.Serialize(new { businessDate = businessDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }), startedAt);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        try
        {
            var from = businessDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var to = from.AddDays(1);

            var erpOrders = await db.Orders.AsNoTracking()
                .Where(o => o.OrderDate >= from && o.OrderDate < to)
                .Select(o => new { o.ExternalOrderId, o.TotalAmount, o.Status })
                .ToListAsync(ct).ConfigureAwait(false);
            var erpShipments = await db.Shipments.AsNoTracking()
                .Where(s => s.Order!.OrderDate >= from && s.Order.OrderDate < to)
                .Select(s => new { s.ShipmentNumber, s.Status })
                .ToListAsync(ct).ConfigureAwait(false);
            var erpInvoices = await db.Invoices.AsNoTracking()
                .Where(i => i.Order!.OrderDate >= from && i.Order.OrderDate < to)
                .Select(i => new { i.InvoiceNumber, i.Amount, i.Status })
                .ToListAsync(ct).ConfigureAwait(false);

            var storeOrders = await FetchAsync(t => _store.ListOrdersForDateAsync(businessDate, _options.PageSize, t), ct).ConfigureAwait(false);
            var shipments = await FetchAsync(t => _shipping.ListShipmentsForDateAsync(businessDate, _options.PageSize, t), ct).ConfigureAwait(false);
            var invoices = await FetchAsync(t => _accounting.ListInvoicesForDateAsync(businessDate, _options.PageSize, t), ct).ConfigureAwait(false);

            var findings = new List<MismatchFinding>();
            findings.AddRange(ReconciliationEngine.Compare(ExternalSystem.Store, "Order",
                erpOrders.Select(o => new ReconRecord(o.ExternalOrderId, o.TotalAmount, o.Status.ToString())),
                storeOrders.Where(o => o.OrderId is not null).Select(o => new ReconRecord(o.OrderId!, o.Total))));
            findings.AddRange(ReconciliationEngine.Compare(ExternalSystem.Shipping, "Shipment",
                erpShipments.Select(s => new ReconRecord(s.ShipmentNumber, null, $"status {s.Status}")),
                shipments.Select(s => new ReconRecord(s.ShipmentNumber))));
            findings.AddRange(ReconciliationEngine.Compare(ExternalSystem.Accounting, "Invoice",
                erpInvoices.Select(i => new ReconRecord(i.InvoiceNumber, i.Amount, $"status {i.Status}")),
                invoices.Select(i => new ReconRecord(i.InvoiceNumber, i.Amount))));

            foreach (var f in findings)
            {
                run.Mismatches.Add(new ReconciliationMismatch
                {
                    System = f.System,
                    EntityType = f.EntityType,
                    EntityKey = f.EntityKey,
                    Type = f.Type,
                    ErpValue = f.ErpValue,
                    ExternalValue = f.ExternalValue,
                    Details = f.Details.Length <= 1000 ? f.Details : f.Details[..1000]
                });
            }

            run.ErpRecordsChecked = erpOrders.Count + erpShipments.Count + erpInvoices.Count;
            run.ExternalRecordsChecked = storeOrders.Count + shipments.Count + invoices.Count;
            run.MismatchCount = findings.Count;
            run.Status = ReconciliationStatus.Completed;
            run.CompletedAt = _time.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            _logger.LogInformation("Reconciliation {RunId} for {Date}: {Count} mismatches", run.Id, businessDate, findings.Count);
        }
        catch (Exception ex) when (ex is ExternalCallException or DbUpdateException)
        {
            _logger.LogError(ex, "Reconciliation {RunId} failed", run.Id);
            db.ChangeTracker.Clear();
            var error = ex.Message.Length <= 2000 ? ex.Message : ex.Message[..2000];
            var failedAt = _time.GetUtcNow().UtcDateTime;
            var runId = run.Id;
            await db.ReconciliationRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, ReconciliationStatus.Failed)
                .SetProperty(r => r.Error, error)
                .SetProperty(r => r.CompletedAt, failedAt), ct).ConfigureAwait(false);
            run.Status = ReconciliationStatus.Failed;
            run.Error = ex.Message;
        }

        return run;
    }

    private Task<List<T>> FetchAsync<T>(Func<CancellationToken, Task<List<T>>> fetch, CancellationToken ct) =>
        _retry.ExecuteAsync((_, token) => fetch(token),
            new RetrySettings(_options.FetchMaxAttempts, _syncOptions.BaseBackoff, _syncOptions.MaxBackoff),
            ex => ex is ExternalCallException { IsTransient: true }, null, ct);
}
