using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.External;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ErpBridge.Core.Sync;

public enum ImportResult { Imported, OnHold, Duplicate, DeadLettered, Invalid, Failed }

public sealed record ImportOutcome(ImportResult Result, string? Error = null)
{
    public bool InErp => Result is ImportResult.Imported or ImportResult.OnHold or ImportResult.Duplicate;
}

public sealed record PullResult(int Received, int Imported, int Duplicates, int DeadLettered, int Failed, bool FetchFailed, bool Paused)
{
    public static readonly PullResult PausedResult = new(0, 0, 0, 0, 0, false, true);
}

/// <summary>
/// Inbound side: pulls new orders from the store feed and writes them into the ERP.
/// Each order is imported in one database transaction that also records its idempotency key and
/// queues the outbound shipment and invoice messages (transactional outbox).
/// </summary>
public sealed class StoreOrderImporter
{
    public const string CheckpointName = "store-orders.after-sequence";

    private readonly IDbContextFactory<ErpDbContext> _factory;
    private readonly IStoreClient _store;
    private readonly SyncLogWriter _log;
    private readonly IDbErrorClassifier _dbErrors;
    private readonly ChannelControl _channels;
    private readonly TimeProvider _time;
    private readonly SyncOptions _options;
    private readonly RetryExecutor _retry;
    private readonly ILogger<StoreOrderImporter> _logger;

    private Catalog? _catalog;
    private DateTime _catalogLoadedAt;

    public StoreOrderImporter(
        IDbContextFactory<ErpDbContext> factory, IStoreClient store, SyncLogWriter log, IDbErrorClassifier dbErrors,
        ChannelControl channels, TimeProvider time, IOptions<SyncOptions> options, RetryExecutor retry, ILogger<StoreOrderImporter> logger)
    {
        _factory = factory;
        _store = store;
        _log = log;
        _dbErrors = dbErrors;
        _channels = channels;
        _time = time;
        _options = options.Value;
        _retry = retry;
        _logger = logger;
    }

    public static string IdempotencyKeyFor(string orderId) => $"store-order:{orderId}";
    public static string OrderNumberFor(string orderId) => $"ERP-{orderId}";
    public static string ShipmentNumberFor(string orderId) => $"SHP-{orderId}";
    public static string InvoiceNumberFor(string orderId) => $"INV-{orderId}";

    public async Task<PullResult> PullOnceAsync(CancellationToken ct)
    {
        var paused = await _channels.GetPausedAsync(ct).ConfigureAwait(false);
        if (paused.Contains(SyncChannels.StoreOrders)) return PullResult.PausedResult;

        var after = await LoadCheckpointAsync(ct).ConfigureAwait(false);
        var correlationId = NewCorrelationId();
        var sw = Stopwatch.StartNew();

        StoreOrderPage page;
        try
        {
            page = await _retry.ExecuteAsync(
                (_, token) => _store.GetOrdersAsync(after, _options.StorePageSize, token),
                new RetrySettings(_options.StoreFetchMaxAttempts, _options.BaseBackoff, _options.MaxBackoff),
                ex => ex is ExternalCallException { IsTransient: true },
                (attempt, ex, wait) => _log.WriteAsync(SyncDirection.Inbound, ExternalSystem.Store, "FetchOrders", $"after:{after}",
                    SyncOutcome.Retry, attempt, (int)sw.ElapsedMilliseconds, null,
                    $"{ex.Message} Retrying in {wait.TotalMilliseconds:0} ms.", correlationId, ct),
                ct).ConfigureAwait(false);
        }
        catch (ExternalCallException ex)
        {
            await _log.WriteAsync(SyncDirection.Inbound, ExternalSystem.Store, "FetchOrders", $"after:{after}", SyncOutcome.Failed,
                _options.StoreFetchMaxAttempts, (int)sw.ElapsedMilliseconds, null, ex.Message, correlationId, ct).ConfigureAwait(false);
            return new PullResult(0, 0, 0, 0, 0, FetchFailed: true, Paused: false);
        }

        int imported = 0, duplicates = 0, deadLettered = 0, failed = 0;
        await GetCatalogAsync(ct).ConfigureAwait(false);
        await Parallel.ForEachAsync(page.Items,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _options.StoreImportParallelism), CancellationToken = ct },
            async (dto, token) =>
            {
                var outcome = await ImportAsync(dto, correlationId, replayOfDeadLetterId: null, token).ConfigureAwait(false);
                switch (outcome.Result)
                {
                    case ImportResult.Imported:
                    case ImportResult.OnHold: Interlocked.Increment(ref imported); break;
                    case ImportResult.Duplicate: Interlocked.Increment(ref duplicates); break;
                    case ImportResult.DeadLettered: Interlocked.Increment(ref deadLettered); break;
                    default: Interlocked.Increment(ref failed); break;
                }
            }).ConfigureAwait(false);

        // A database failure on one order stops the cursor so that order is picked up again next poll.
        // Everything else (imported, duplicate, dead-lettered) is final, so the cursor can move past it.
        if (failed == 0 && page.NextSequence > after)
            await SaveCheckpointAsync(page.NextSequence, ct).ConfigureAwait(false);

        return new PullResult(page.Items.Count, imported, duplicates, deadLettered, failed, false, false);
    }

    /// <summary>
    /// Imports one store order. <paramref name="replayOfDeadLetterId"/> is set when an operator replays a dead letter;
    /// in that case a payload that is still invalid is reported back instead of creating a second dead letter.
    /// </summary>
    public async Task<ImportOutcome> ImportAsync(StoreOrderDto dto, string correlationId, long? replayOfDeadLetterId, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var entityKey = string.IsNullOrWhiteSpace(dto.OrderId) ? $"seq:{dto.Sequence}" : dto.OrderId!;
        var operation = replayOfDeadLetterId is null ? "ImportOrder" : "ReplayImportOrder";
        var catalog = await GetCatalogAsync(ct).ConfigureAwait(false);

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // Fast path for redeliveries. The unique key below is the real guarantee; this just avoids a doomed transaction.
        if (!string.IsNullOrWhiteSpace(dto.OrderId))
        {
            var key = IdempotencyKeyFor(dto.OrderId!);
            if (await db.ProcessedMessages.AsNoTracking().AnyAsync(p => p.IdempotencyKey == key, ct).ConfigureAwait(false))
            {
                await LogAsync(operation, entityKey, SyncOutcome.Duplicate, sw, null, "Already imported; skipped by idempotency key.", correlationId, ct).ConfigureAwait(false);
                return new ImportOutcome(ImportResult.Duplicate);
            }
        }

        var errors = StoreOrderValidator.Validate(dto, catalog.Skus);
        if (errors.Count > 0)
        {
            var error = string.Join(" ", errors);
            if (replayOfDeadLetterId is not null)
            {
                await LogAsync(operation, entityKey, SyncOutcome.Failed, sw, null, $"Replayed payload still invalid: {error}", correlationId, ct).ConfigureAwait(false);
                return new ImportOutcome(ImportResult.Invalid, error);
            }

            await DeadLetterInvalidAsync(db, dto, entityKey, error, correlationId, ct).ConfigureAwait(false);
            await LogAsync(operation, entityKey, SyncOutcome.DeadLettered, sw, null, error, correlationId, ct).ConfigureAwait(false);
            return new ImportOutcome(ImportResult.DeadLettered, error);
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var status = await ImportInTransactionAsync(db, dto, catalog, reserveStock: true, replayOfDeadLetterId, ct).ConfigureAwait(false);
                if (status is null)
                {
                    // Not enough stock for at least one line: the reservation transaction was rolled back; import on hold instead.
                    db.ChangeTracker.Clear();
                    status = await ImportInTransactionAsync(db, dto, catalog, reserveStock: false, replayOfDeadLetterId, ct).ConfigureAwait(false);
                }

                var latency = (int)(_time.GetUtcNow().UtcDateTime - AsUtc(dto.CreatedAt)).TotalMilliseconds;
                var message = status == OrderStatus.OnHold ? "Imported on hold: insufficient stock." : "Imported; shipment and invoice queued.";
                await LogAsync(operation, entityKey, SyncOutcome.Success, sw, latency, message, correlationId, ct).ConfigureAwait(false);
                return new ImportOutcome(status == OrderStatus.OnHold ? ImportResult.OnHold : ImportResult.Imported);
            }
            catch (DbUpdateException ex) when (_dbErrors.IsUniqueViolation(ex))
            {
                // Either a concurrent delivery of the same order won the race (a duplicate), or two orders for the
                // same new customer raced to create it (try once more: the customer exists now).
                db.ChangeTracker.Clear();
                await using var check = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
                var key = IdempotencyKeyFor(dto.OrderId!);
                if (await check.ProcessedMessages.AsNoTracking().AnyAsync(p => p.IdempotencyKey == key, ct).ConfigureAwait(false))
                {
                    await LogAsync(operation, entityKey, SyncOutcome.Duplicate, sw, null, "Concurrent duplicate rejected by unique key.", correlationId, ct).ConfigureAwait(false);
                    return new ImportOutcome(ImportResult.Duplicate);
                }
                if (attempt < 2) continue;

                _logger.LogError(ex, "Unique constraint violation importing {OrderId}", entityKey);
                await LogAsync(operation, entityKey, SyncOutcome.Failed, sw, null, $"Rolled back: {ex.InnerException?.Message ?? ex.Message}", correlationId, ct).ConfigureAwait(false);
                return new ImportOutcome(ImportResult.Failed, ex.InnerException?.Message ?? ex.Message);
            }
            catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException or InvalidOperationException)
            {
                // Deadlock victims and transient database errors get one more go before the order is left for the next poll.
                db.ChangeTracker.Clear();
                if (attempt < 2) continue;
                _logger.LogError(ex, "Database error importing {OrderId}", entityKey);
                await LogAsync(operation, entityKey, SyncOutcome.Failed, sw, null, $"Rolled back: {ex.InnerException?.Message ?? ex.Message}", correlationId, ct).ConfigureAwait(false);
                return new ImportOutcome(ImportResult.Failed, ex.Message);
            }
        }
    }

    /// <summary>Returns the resulting status, or null when stock could not be reserved (the transaction is rolled back).</summary>
    private async Task<OrderStatus?> ImportInTransactionAsync(
        ErpDbContext db, StoreOrderDto dto, Catalog catalog, bool reserveStock, long? replayOfDeadLetterId, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var orderId = dto.OrderId!;
        var email = dto.Customer!.Email!.Trim().ToLowerInvariant();

        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        if (reserveStock)
        {
            // Fixed lock order (by product id) so concurrent imports cannot deadlock on inventory rows.
            foreach (var group in dto.Lines!.GroupBy(l => catalog.Products[l.Sku!].Id).OrderBy(g => g.Key))
            {
                var productId = group.Key;
                var quantity = group.Sum(l => l.Quantity);
                // Conditional, atomic update: never reserves stock that is not there, even with concurrent writers.
                var rows = await db.Inventory
                    .Where(i => i.ProductId == productId && i.QuantityOnHand - i.QuantityReserved >= quantity)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(i => i.QuantityReserved, i => i.QuantityReserved + quantity)
                        .SetProperty(i => i.UpdatedAt, now), ct).ConfigureAwait(false);
                if (rows == 0)
                {
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                    return null;
                }
            }
        }

        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Email == email, ct).ConfigureAwait(false);
        if (customer is null)
        {
            customer = new Customer
            {
                CustomerNumber = CustomerNumberFor(email),
                Email = email,
                Name = dto.Customer.Name!.Trim(),
                CreatedAt = now
            };
            db.Customers.Add(customer);
        }

        var status = reserveStock ? OrderStatus.Allocated : OrderStatus.OnHold;
        var orderDate = AsUtc(dto.CreatedAt);
        var order = new Order
        {
            OrderNumber = OrderNumberFor(orderId),
            ExternalOrderId = orderId,
            SourceSystem = "STORE",
            Customer = customer,
            OrderDate = orderDate,
            ImportedAt = now,
            Status = status,
            TotalAmount = dto.Total,
            Currency = dto.Currency!.ToUpperInvariant(),
            Lines = dto.Lines!.Select((l, i) => new OrderLine
            {
                LineNumber = i + 1,
                ProductId = catalog.Products[l.Sku!].Id,
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                LineTotal = l.Quantity * l.UnitPrice
            }).ToList()
        };
        db.Orders.Add(order);

        if (status == OrderStatus.Allocated)
        {
            var correlationId = NewCorrelationId();
            var shipment = new Shipment { ShipmentNumber = ShipmentNumberFor(orderId), Order = order, Status = ShipmentStatus.Pending, CreatedAt = now };
            var invoice = new Invoice
            {
                InvoiceNumber = InvoiceNumberFor(orderId), Order = order, Amount = order.TotalAmount, Currency = order.Currency,
                Status = InvoiceStatus.Pending, IssuedAt = now
            };
            db.Shipments.Add(shipment);
            db.Invoices.Add(invoice);

            var shipmentRequest = new CreateShipmentRequest(
                shipment.ShipmentNumber, order.OrderNumber, orderId, orderDate, customer.Name, customer.Email,
                dto.Lines!.Sum(l => catalog.Products[l.Sku!].WeightKg * l.Quantity),
                dto.Lines!.Select(l => new ShipmentLineDto(l.Sku!, l.Quantity)).ToList());
            var invoiceRequest = new PostInvoiceRequest(
                invoice.InvoiceNumber, order.OrderNumber, orderId, orderDate, customer.Email, invoice.Amount, invoice.Currency, now);

            db.OutboxMessages.Add(NewOutbox(OutboxMessageTypes.CreateShipment, ExternalSystem.Shipping, order, shipment.ShipmentNumber,
                Json.Serialize(shipmentRequest), $"shipment:{shipment.ShipmentNumber}", correlationId, now));
            db.OutboxMessages.Add(NewOutbox(OutboxMessageTypes.PostInvoice, ExternalSystem.Accounting, order, invoice.InvoiceNumber,
                Json.Serialize(invoiceRequest), $"invoice:{invoice.InvoiceNumber}", correlationId, now));
        }

        db.ProcessedMessages.Add(new ProcessedMessage
        {
            IdempotencyKey = IdempotencyKeyFor(orderId),
            Source = ExternalSystem.Store,
            ProcessedAt = now,
            EntityRef = order.OrderNumber
        });

        // Order, lines, customer, shipment, invoice, both outbox messages and the idempotency key: one SaveChanges, one transaction.
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // An earlier bad delivery of this order may be sitting in the dead-letter table; the good copy supersedes it.
        var replayId = replayOfDeadLetterId ?? 0;
        await db.DeadLetters
            .Where(d => d.Direction == SyncDirection.Inbound && d.EntityKey == orderId && d.Status == DeadLetterStatus.Open && d.Id != replayId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Status, DeadLetterStatus.Resolved)
                .SetProperty(d => d.ResolvedAt, now)
                .SetProperty(d => d.ResolvedBy, "system")
                .SetProperty(d => d.ResolutionNote, "Superseded: a later delivery of this order imported successfully.")
                .SetProperty(d => d.UpdatedAt, now), ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return status;
    }

    private static OutboxMessage NewOutbox(string type, ExternalSystem target, Order order, string aggregateRef, string payload,
        string idempotencyKey, string correlationId, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        MessageType = type,
        Target = target,
        Order = order,
        AggregateRef = aggregateRef,
        Payload = payload,
        IdempotencyKey = idempotencyKey,
        Status = OutboxStatus.Pending,
        Attempts = 0,
        CreatedAt = now,
        NextAttemptAt = now,
        CorrelationId = correlationId
    };

    private async Task DeadLetterInvalidAsync(ErpDbContext db, StoreOrderDto dto, string entityKey, string error, string correlationId, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var existing = await db.DeadLetters.FirstOrDefaultAsync(d =>
            d.Direction == SyncDirection.Inbound && d.EntityKey == entityKey &&
            (d.Status == DeadLetterStatus.Open || d.Status == DeadLetterStatus.Replaying), ct).ConfigureAwait(false);

        if (existing is not null)
        {
            // The same bad order delivered again: one dead letter, with a count, rather than many.
            existing.Attempts++;
            existing.Error = Truncate(error, 2000);
            existing.Payload = Json.Serialize(dto);
            existing.UpdatedAt = now;
        }
        else
        {
            db.DeadLetters.Add(new DeadLetter
            {
                Direction = SyncDirection.Inbound,
                System = ExternalSystem.Store,
                MessageType = "StoreOrder",
                EntityKey = Truncate(entityKey, 64),
                Payload = Json.Serialize(dto),
                Reason = DeadLetterReasons.Validation,
                Error = Truncate(error, 2000),
                Attempts = 1,
                Status = DeadLetterStatus.Open,
                CreatedAt = now,
                UpdatedAt = now,
                CorrelationId = correlationId
            });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task<long> LoadCheckpointAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var cp = await db.Checkpoints.AsNoTracking().FirstOrDefaultAsync(c => c.Name == CheckpointName, ct).ConfigureAwait(false);
        return cp is null ? 0 : long.Parse(cp.Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task SaveCheckpointAsync(long value, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var cp = await db.Checkpoints.FirstOrDefaultAsync(c => c.Name == CheckpointName, ct).ConfigureAwait(false);
        if (cp is null)
        {
            cp = new SyncCheckpoint { Name = CheckpointName };
            db.Checkpoints.Add(cp);
        }
        cp.Value = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        cp.UpdatedAt = _time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task<Catalog> GetCatalogAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        if (_catalog is not null && now - _catalogLoadedAt < TimeSpan.FromMinutes(5)) return _catalog;

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var products = await db.Products.AsNoTracking().Where(p => p.IsActive)
            .Select(p => new { p.Sku, p.Id, p.WeightKg }).ToListAsync(ct).ConfigureAwait(false);
        var map = products.ToDictionary(p => p.Sku, p => new CatalogProduct(p.Id, p.WeightKg), StringComparer.Ordinal);
        _catalog = new Catalog(map.Keys.ToHashSet(StringComparer.Ordinal), map);
        _catalogLoadedAt = now;
        return _catalog;
    }

    private Task LogAsync(string operation, string entityKey, SyncOutcome outcome, Stopwatch sw, int? latencyMs, string message, string correlationId, CancellationToken ct) =>
        _log.WriteAsync(SyncDirection.Inbound, ExternalSystem.Store, operation, entityKey, outcome, 1, (int)sw.ElapsedMilliseconds, latencyMs, message, correlationId, ct);

    internal static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static string CustomerNumberFor(string email)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(email));
        return "WEB-" + Convert.ToHexString(hash, 0, 5);
    }

    internal static string NewCorrelationId() => Guid.NewGuid().ToString("N")[..16];

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private sealed record CatalogProduct(int Id, decimal WeightKg);

    private sealed record Catalog(IReadOnlySet<string> Skus, IReadOnlyDictionary<string, CatalogProduct> Products);
}
