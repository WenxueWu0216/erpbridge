using ErpBridge.Mocks.Common;
using Microsoft.AspNetCore.Mvc;

namespace ErpBridge.Mocks.Shipping;

public sealed record ShipmentLine(string Sku, int Quantity);

public sealed record CreateShipment(string? ShipmentNumber, string? OrderNumber, string? ExternalOrderId, DateTime OrderDate,
    string? CustomerName, string? CustomerEmail, decimal TotalWeightKg, List<ShipmentLine>? Lines);

public sealed record ShipmentRecord(string ShipmentId, string ShipmentNumber, string OrderNumber, DateTime OrderDate,
    string TrackingNumber, string Carrier, DateTime CreatedAt);

public sealed record ShipmentAck(string ShipmentId, string TrackingNumber, string Carrier);

/// <summary>Mock carrier API. Creates shipments, honours Idempotency-Key, lists shipments for reconciliation.</summary>
public static class ShippingMockApp
{
    private static readonly string[] Carriers = { "FastFreight", "BlueLine Logistics", "Parcelo" };

    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = MockHost.CreateBuilder(args, configure);
        builder.Services.AddSingleton<IdempotentRecordStore<ShipmentRecord>>();
        var app = builder.Build();
        app.UseMockDefaults("shipping");
        long counter = 0;

        app.MapPost("/api/shipments", (CreateShipment body, [FromHeader(Name = "Idempotency-Key")] string? key,
            IdempotentRecordStore<ShipmentRecord> store, FaultInjector faults, TimeProvider time) =>
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                faults.Stats.Increment(MockStats.Names.Rejected400);
                return Results.BadRequest(new { error = "Idempotency-Key header is required." });
            }
            if (string.IsNullOrWhiteSpace(body.ShipmentNumber) || string.IsNullOrWhiteSpace(body.OrderNumber) ||
                body.Lines is null || body.Lines.Count == 0 || body.Lines.Any(l => l.Quantity <= 0))
            {
                faults.Stats.Increment(MockStats.Names.Rejected400);
                return Results.BadRequest(new { error = "shipmentNumber, orderNumber and at least one line with a positive quantity are required." });
            }

            var (record, created) = store.GetOrCreate(key, () =>
            {
                var n = Interlocked.Increment(ref counter);
                return new ShipmentRecord($"SH{n:D8}", body.ShipmentNumber!, body.OrderNumber!, body.OrderDate,
                    $"1Z{faults.Next(int.MaxValue):D10}", Carriers[n % Carriers.Length], time.GetUtcNow().UtcDateTime);
            });
            faults.Stats.Increment(created ? MockStats.Names.RecordsCreated : MockStats.Names.IdempotentReplays);

            if (faults.Roll(faults.Settings.BadPayloadRate))
            {
                // The shipment exists, but the client cannot read our answer.
                faults.Stats.Increment(MockStats.Names.BadPayloadsInjected);
                return Results.Text("{\"shipmentId\":\"" + record.ShipmentId + "\",\"trackingNu", "application/json", statusCode: 200);
            }

            var ack = new ShipmentAck(record.ShipmentId, record.TrackingNumber, record.Carrier);
            return created ? Results.Created($"/api/shipments/{record.ShipmentId}", ack) : Results.Ok(ack);
        });

        app.MapGet("/api/shipments", (DateOnly date, int? page, int? pageSize, IdempotentRecordStore<ShipmentRecord> store) =>
        {
            var all = store.Where(r => DateOnly.FromDateTime(r.OrderDate) == date)
                .Select(r => new { r.ShipmentId, r.ShipmentNumber, r.OrderNumber, r.OrderDate })
                .ToList();
            return Results.Ok(MockHost.Paginate(all, page ?? 1, pageSize ?? 1000));
        });

        app.MapGet("/_admin/count", (IdempotentRecordStore<ShipmentRecord> store) => Results.Ok(new { count = store.Count }));

        app.MapPost("/_admin/tamper", (TamperRequest request, IdempotentRecordStore<ShipmentRecord> store, FaultInjector faults) =>
        {
            var candidates = store.Where(r => request.Date is null || DateOnly.FromDateTime(r.OrderDate) == request.Date);
            try
            {
                // Shipments carry no amount, so only deletions and duplicates apply here.
                var (delete, duplicate, _) = TamperPicker.Pick(candidates, request with { AmountMismatchCount = 0 }, faults);
                foreach (var r in delete) store.Remove(r);
                foreach (var r in duplicate) store.Add(r with { ShipmentId = r.ShipmentId + "-DUP" });
                return Results.Ok(new TamperResult(delete.Select(r => r.ShipmentNumber).ToList(), duplicate.Select(r => r.ShipmentNumber).ToList(), new()));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/_admin/reset", (IdempotentRecordStore<ShipmentRecord> store, FaultInjector faults) =>
        {
            store.Clear();
            faults.Stats.Reset();
            return Results.NoContent();
        });

        return app;
    }
}

public static class Program
{
    public static void Main(string[] args) => ShippingMockApp.Create(args).Run();
}
