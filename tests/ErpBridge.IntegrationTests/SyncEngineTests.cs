using ErpBridge.Core.Common;
using ErpBridge.Core.Domain;
using ErpBridge.Core.External;
using ErpBridge.Core.Sync;
using ErpBridge.Mocks.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ErpBridge.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public sealed class SyncEngineTests : IAsyncLifetime
{
    private readonly IntegrationFixture _f;

    public SyncEngineTests(IntegrationFixture fixture) => _f = fixture;

    public Task InitializeAsync() => _f.ClearAllFaultsAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task PullAllAsync()
    {
        await using var scope = _f.CreateScope();
        var importer = scope.ServiceProvider.GetRequiredService<StoreOrderImporter>();
        for (var i = 0; i < 20; i++)
        {
            var result = await importer.PullOnceAsync(CancellationToken.None);
            if (result.Received == 0 && !result.FetchFailed) return;
        }
    }

    private async Task DispatchAllAsync()
    {
        await using var scope = _f.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcher>();
        for (var i = 0; i < 50; i++)
        {
            await dispatcher.DispatchDueAsync(CancellationToken.None);
            await using var db = _f.CreateDb();
            if (!await db.OutboxMessages.AnyAsync(m => m.Status == OutboxStatus.Pending)) return;
            await Task.Delay(60);
        }
    }

    [Fact]
    public async Task Import_writes_order_lines_stock_reservation_and_outbox_in_one_transaction()
    {
        int reservedBefore;
        await using (var db = _f.CreateDb()) reservedBefore = await db.Inventory.SumAsync(i => i.QuantityReserved);

        var ids = await _f.GenerateStoreOrdersAsync(5);
        await PullAllAsync();

        await using var check = _f.CreateDb();
        var orders = await check.Orders.Include(o => o.Lines).Where(o => ids.Contains(o.ExternalOrderId)).ToListAsync();
        Assert.Equal(5, orders.Count);
        Assert.All(orders, o =>
        {
            Assert.Equal(OrderStatus.Allocated, o.Status);
            Assert.NotEmpty(o.Lines);
            Assert.Equal(o.TotalAmount, o.Lines.Sum(l => l.LineTotal));
        });
        var orderIds = orders.Select(o => o.Id).ToList();
        Assert.Equal(10, await check.OutboxMessages.CountAsync(m => orderIds.Contains(m.OrderId) && m.Status == OutboxStatus.Pending));
        var keys = ids.Select(StoreOrderImporter.IdempotencyKeyFor).ToList();
        Assert.Equal(5, await check.ProcessedMessages.CountAsync(p => keys.Contains(p.IdempotencyKey)));
        Assert.Equal(reservedBefore + orders.SelectMany(o => o.Lines).Sum(l => l.Quantity), await check.Inventory.SumAsync(i => i.QuantityReserved));
    }

    [Fact]
    public async Task Duplicate_deliveries_in_the_feed_are_written_once()
    {
        await _f.SetFaultsAsync(ExternalSystem.Store, new FaultSettings { DuplicateRate = 1.0 });
        var ids = await _f.GenerateStoreOrdersAsync(4);
        await PullAllAsync();

        await using var db = _f.CreateDb();
        Assert.Equal(4, await db.Orders.CountAsync(o => ids.Contains(o.ExternalOrderId)));
        Assert.Equal(4, await db.SyncLog.CountAsync(l => ids.Contains(l.EntityKey) && l.Outcome == SyncOutcome.Duplicate));
    }

    [Fact]
    public async Task Concurrent_imports_of_the_same_order_write_it_once()
    {
        var id = (await _f.GenerateStoreOrdersAsync(1))[0];
        await using var scope = _f.CreateScope();
        var order = await scope.ServiceProvider.GetRequiredService<IStoreClient>().GetOrderAsync(id, CancellationToken.None);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var s = _f.CreateScope();
            return await s.ServiceProvider.GetRequiredService<StoreOrderImporter>().ImportAsync(order, "test", null, CancellationToken.None);
        }));

        Assert.Equal(1, outcomes.Count(o => o.Result == ImportResult.Imported));
        Assert.Equal(5, outcomes.Count(o => o.Result == ImportResult.Duplicate));
        await using var db = _f.CreateDb();
        Assert.Equal(1, await db.Orders.CountAsync(o => o.ExternalOrderId == id));
        Assert.Equal(2, await db.OutboxMessages.CountAsync(m => m.Order!.ExternalOrderId == id));
    }

    [Fact]
    public async Task Good_delivery_closes_an_open_dead_letter_left_by_an_earlier_bad_copy()
    {
        var id = (await _f.GenerateStoreOrdersAsync(1)).Single();
        long dlId;
        await using (var db = _f.CreateDb())
        {
            var earlier = new DeadLetter
            {
                Direction = SyncDirection.Inbound, System = ExternalSystem.Store, MessageType = "StoreOrder", EntityKey = id,
                Payload = "{\"orderId\":\"" + id + "\"}", Reason = DeadLetterReasons.Validation, Error = "Total does not match lines", Attempts = 1,
                Status = DeadLetterStatus.Open, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow, CorrelationId = "earlier-bad-copy"
            };
            db.DeadLetters.Add(earlier);
            await db.SaveChangesAsync();
            dlId = earlier.Id;
        }

        await PullAllAsync();

        await using var after = _f.CreateDb();
        Assert.Equal(1, await after.Orders.CountAsync(o => o.ExternalOrderId == id));
        var letter = await after.DeadLetters.SingleAsync(d => d.Id == dlId);
        Assert.Equal(DeadLetterStatus.Resolved, letter.Status);
        Assert.Equal("system", letter.ResolvedBy);
        Assert.StartsWith("Superseded", letter.ResolutionNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bad_payload_is_dead_lettered_and_replay_recovers_it_once_the_source_is_clean()
    {
        await _f.SetFaultsAsync(ExternalSystem.Store, new FaultSettings { BadPayloadRate = 1.0, Seed = 3 });
        var ids = await _f.GenerateStoreOrdersAsync(3);
        await PullAllAsync();

        await using (var db = _f.CreateDb())
        {
            Assert.Equal(0, await db.Orders.CountAsync(o => ids.Contains(o.ExternalOrderId)));
            var letters = await db.DeadLetters.Where(d => ids.Contains(d.EntityKey)).ToListAsync();
            Assert.Equal(3, letters.Count);
            Assert.All(letters, d =>
            {
                Assert.Equal(DeadLetterStatus.Open, d.Status);
                Assert.Equal(DeadLetterReasons.Validation, d.Reason);
                Assert.Equal(SyncDirection.Inbound, d.Direction);
            });
        }

        await _f.ClearAllFaultsAsync();
        await using var scope = _f.CreateScope();
        long[] dlIds;
        await using (var db = _f.CreateDb()) dlIds = await db.DeadLetters.Where(d => ids.Contains(d.EntityKey)).Select(d => d.Id).ToArrayAsync();
        var replay = await scope.ServiceProvider.GetRequiredService<DeadLetterService>().ReplayAsync(dlIds, new Actor("operator"), CancellationToken.None);
        Assert.Equal(3, replay.Queued);
        await scope.ServiceProvider.GetRequiredService<InboundReplayProcessor>().ProcessPendingAsync(CancellationToken.None);

        await using var after = _f.CreateDb();
        Assert.Equal(3, await after.Orders.CountAsync(o => ids.Contains(o.ExternalOrderId)));
        Assert.All(await after.DeadLetters.Where(d => dlIds.Contains(d.Id)).ToListAsync(), d =>
        {
            Assert.Equal(DeadLetterStatus.Recovered, d.Status);
            Assert.Equal("operator", d.LastReplayedBy);
        });
        var idText = dlIds.Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(3, await after.AuditLog.CountAsync(a => a.Action == AuditActions.DeadLetterReplay && a.Username == "operator" && idText.Contains(a.EntityId!)));
    }

    [Fact]
    public async Task Outbox_delivery_marks_shipment_sent_invoice_posted_and_order_completed()
    {
        var ids = await _f.GenerateStoreOrdersAsync(3);
        await PullAllAsync();
        await DispatchAllAsync();

        await using var db = _f.CreateDb();
        var orders = await db.Orders.Where(o => ids.Contains(o.ExternalOrderId)).ToListAsync();
        Assert.All(orders, o => Assert.Equal(OrderStatus.Completed, o.Status));
        Assert.All(orders, o => Assert.NotNull(o.CompletedAt));
        Assert.Equal(3, await db.Shipments.CountAsync(s => ids.Contains(s.Order!.ExternalOrderId) && s.Status == ShipmentStatus.Sent && s.TrackingNumber != null));
        Assert.Equal(3, await db.Invoices.CountAsync(i => ids.Contains(i.Order!.ExternalOrderId) && i.Status == InvoiceStatus.Posted && i.ExternalInvoiceId != null));
    }

    [Fact]
    public async Task Retry_after_a_timeout_that_was_processed_does_not_create_a_duplicate()
    {
        var id = (await _f.GenerateStoreOrdersAsync(1))[0];
        await PullAllAsync();
        var replaysBefore = await _f.MockStatAsync(ExternalSystem.Shipping, MockStats.Names.IdempotentReplays);

        // The carrier processes the request but answers too late: ERPBridge cannot know it worked.
        await _f.SetFaultsAsync(ExternalSystem.Shipping, new FaultSettings { TimeoutRate = 1.0, TimeoutDelayMs = 1500 });
        Guid messageId;
        await using (var db = _f.CreateDb())
            messageId = await db.OutboxMessages.Where(m => m.Order!.ExternalOrderId == id && m.Target == ExternalSystem.Shipping).Select(m => m.Id).SingleAsync();

        await using var scope = _f.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcher>();
        Assert.Equal(DispatchResult.RetryScheduled, await dispatcher.DispatchAsync(messageId, CancellationToken.None));

        await _f.ClearAllFaultsAsync();
        await Task.Delay(100);
        Assert.Equal(DispatchResult.Delivered, await dispatcher.DispatchAsync(messageId, CancellationToken.None));

        Assert.Equal(replaysBefore + 1, await _f.MockStatAsync(ExternalSystem.Shipping, MockStats.Names.IdempotentReplays));
        await using var check = _f.CreateDb();
        var message = await check.OutboxMessages.SingleAsync(m => m.Id == messageId);
        Assert.Equal(2, message.Attempts);
        Assert.Equal(OutboxStatus.Succeeded, message.Status);
    }

    [Fact]
    public async Task Outage_exhausts_retries_into_dead_letter_and_replay_recovers_after_it_ends()
    {
        var id = (await _f.GenerateStoreOrdersAsync(1))[0];
        await PullAllAsync();
        using (var c = _f.MockClient(ExternalSystem.Accounting))
            (await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(c, "/_faults/outage", new OutageRequest(300))).EnsureSuccessStatusCode();

        Guid messageId;
        await using (var db = _f.CreateDb())
            messageId = await db.OutboxMessages.Where(m => m.Order!.ExternalOrderId == id && m.Target == ExternalSystem.Accounting).Select(m => m.Id).SingleAsync();

        await using var scope = _f.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcher>();
        var results = new List<DispatchResult>();
        for (var i = 0; i < 3; i++)
        {
            await Task.Delay(80);
            results.Add(await dispatcher.DispatchAsync(messageId, CancellationToken.None));
        }
        Assert.Equal(new[] { DispatchResult.RetryScheduled, DispatchResult.RetryScheduled, DispatchResult.DeadLettered }, results);

        DeadLetter dl;
        await using (var db = _f.CreateDb())
        {
            dl = await db.DeadLetters.SingleAsync(d => d.OutboxMessageId == messageId);
            Assert.Equal(DeadLetterReasons.RetriesExhausted, dl.Reason);
            Assert.Equal(DeadLetterStatus.Open, dl.Status);
            Assert.Equal(OrderStatus.Allocated, (await db.Orders.SingleAsync(o => o.ExternalOrderId == id)).Status);
        }

        await _f.ClearAllFaultsAsync();
        await scope.ServiceProvider.GetRequiredService<DeadLetterService>().ReplayAsync(new[] { dl.Id }, new Actor("operator"), CancellationToken.None);
        Assert.Equal(DispatchResult.Delivered, await dispatcher.DispatchAsync(messageId, CancellationToken.None));

        await using var after = _f.CreateDb();
        Assert.Equal(DeadLetterStatus.Recovered, (await after.DeadLetters.SingleAsync(d => d.Id == dl.Id)).Status);
        Assert.Equal(InvoiceStatus.Posted, (await after.Invoices.SingleAsync(i => i.Order!.ExternalOrderId == id)).Status);
    }

    [Fact]
    public async Task Request_rejected_by_the_partner_is_dead_lettered_without_retrying()
    {
        var id = (await _f.GenerateStoreOrdersAsync(1))[0];
        await PullAllAsync();

        Guid messageId;
        await using (var db = _f.CreateDb())
        {
            var message = await db.OutboxMessages.SingleAsync(m => m.Order!.ExternalOrderId == id && m.Target == ExternalSystem.Shipping);
            var request = Json.Deserialize<CreateShipmentRequest>(message.Payload);
            message.Payload = Json.Serialize(request with { Lines = new List<ShipmentLineDto>() });
            await db.SaveChangesAsync();
            messageId = message.Id;
        }

        await using var scope = _f.CreateScope();
        Assert.Equal(DispatchResult.DeadLettered, await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchAsync(messageId, CancellationToken.None));
        await using var check = _f.CreateDb();
        var dl = await check.DeadLetters.SingleAsync(d => d.OutboxMessageId == messageId);
        Assert.Equal(DeadLetterReasons.Rejected, dl.Reason);
        Assert.Equal(1, dl.Attempts);
        Assert.Contains("400", dl.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failure_inside_the_import_transaction_leaves_no_partial_order()
    {
        var id = (await _f.GenerateStoreOrdersAsync(1))[0];
        int reservedBefore;
        await using (var db = _f.CreateDb())
        {
            reservedBefore = await db.Inventory.SumAsync(i => i.QuantityReserved);
            // Plant an outbox row that will collide with the one this import tries to write.
            var anyOrder = await db.Orders.FirstAsync();
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(), MessageType = "Blocker", Target = ExternalSystem.Shipping, OrderId = anyOrder.Id, AggregateRef = "x",
                Payload = "{}", IdempotencyKey = $"shipment:{StoreOrderImporter.ShipmentNumberFor(id)}", Status = OutboxStatus.Succeeded,
                CreatedAt = DateTime.UtcNow, NextAttemptAt = DateTime.UtcNow, CorrelationId = "test"
            });
            await db.SaveChangesAsync();
        }

        await using var scope = _f.CreateScope();
        var order = await scope.ServiceProvider.GetRequiredService<IStoreClient>().GetOrderAsync(id, CancellationToken.None);
        var outcome = await scope.ServiceProvider.GetRequiredService<StoreOrderImporter>().ImportAsync(order, "test", null, CancellationToken.None);

        Assert.Equal(ImportResult.Failed, outcome.Result);
        await using var check = _f.CreateDb();
        Assert.False(await check.Orders.AnyAsync(o => o.ExternalOrderId == id));
        Assert.False(await check.ProcessedMessages.AnyAsync(p => p.IdempotencyKey == StoreOrderImporter.IdempotencyKeyFor(id)));
        Assert.False(await check.Invoices.AnyAsync(i => i.InvoiceNumber == StoreOrderImporter.InvoiceNumberFor(id)));
        Assert.Equal(reservedBefore, await check.Inventory.SumAsync(i => i.QuantityReserved));
        await check.OutboxMessages.Where(m => m.MessageType == "Blocker").ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Order_with_insufficient_stock_is_imported_on_hold_without_outbound_messages()
    {
        int productId;
        await using (var db = _f.CreateDb())
        {
            var item = await db.Inventory.Include(i => i.Product).FirstAsync(i => i.Product!.Sku == "SKU-1050");
            productId = item.ProductId;
            item.QuantityOnHand = item.QuantityReserved;
            await db.SaveChangesAsync();
        }

        try
        {
            var dto = new StoreOrderDto(1, $"SO-HOLD-{Guid.NewGuid():N}"[..20], DateTime.UtcNow, new StoreCustomerDto("hold@example.com", "Hold Test"),
                new List<StoreOrderLineDto> { new("SKU-1050", 1, 10m) }, 10m, "USD");
            await using var scope = _f.CreateScope();
            var outcome = await scope.ServiceProvider.GetRequiredService<StoreOrderImporter>().ImportAsync(dto, "test", null, CancellationToken.None);

            Assert.Equal(ImportResult.OnHold, outcome.Result);
            await using var check = _f.CreateDb();
            var order = await check.Orders.SingleAsync(o => o.ExternalOrderId == dto.OrderId);
            Assert.Equal(OrderStatus.OnHold, order.Status);
            Assert.False(await check.OutboxMessages.AnyAsync(m => m.OrderId == order.Id));
        }
        finally
        {
            await using var db = _f.CreateDb();
            await db.Inventory.Where(i => i.ProductId == productId).ExecuteUpdateAsync(s => s.SetProperty(i => i.QuantityOnHand, 1_000_000));
        }
    }

    [Fact]
    public async Task Paused_channel_is_not_dispatched()
    {
        var id = (await _f.GenerateStoreOrdersAsync(1))[0];
        await PullAllAsync();
        await using (var db = _f.CreateDb())
            await db.ChannelStates.Where(c => c.Channel == SyncChannels.Shipments).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsPaused, true));

        try
        {
            await using var scope = _f.CreateScope();
            var due = await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().GetDueIdsAsync(10_000, CancellationToken.None);
            await using var db = _f.CreateDb();
            var targets = await db.OutboxMessages.Where(m => due.Contains(m.Id)).Select(m => m.Target).Distinct().ToListAsync();
            Assert.DoesNotContain(ExternalSystem.Shipping, targets);
            Assert.Contains(ExternalSystem.Accounting, targets);
        }
        finally
        {
            await using var db = _f.CreateDb();
            await db.ChannelStates.Where(c => c.Channel == SyncChannels.Shipments).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsPaused, false));
        }
    }
}
