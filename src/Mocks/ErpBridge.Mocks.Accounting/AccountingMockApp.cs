using ErpBridge.Mocks.Common;
using Microsoft.AspNetCore.Mvc;

namespace ErpBridge.Mocks.Accounting;

public sealed record PostInvoice(string? InvoiceNumber, string? OrderNumber, string? ExternalOrderId, DateTime OrderDate,
    string? CustomerEmail, decimal Amount, string? Currency, DateTime IssuedAt);

public sealed record InvoiceRecord(string AccountingId, string InvoiceNumber, string OrderNumber, decimal Amount, string Currency,
    DateTime OrderDate, DateTime PostedAt);

public sealed record InvoiceAck(string AccountingId);

/// <summary>Mock accounting/GL API. Posts invoices, honours Idempotency-Key, lists invoices for reconciliation.</summary>
public static class AccountingMockApp
{
    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = MockHost.CreateBuilder(args, configure);
        builder.Services.AddSingleton<IdempotentRecordStore<InvoiceRecord>>();
        var app = builder.Build();
        app.UseMockDefaults("accounting");
        long counter = 0;

        app.MapPost("/api/invoices", (PostInvoice body, [FromHeader(Name = "Idempotency-Key")] string? key,
            IdempotentRecordStore<InvoiceRecord> store, FaultInjector faults, TimeProvider time) =>
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                faults.Stats.Increment(MockStats.Names.Rejected400);
                return Results.BadRequest(new { error = "Idempotency-Key header is required." });
            }
            if (string.IsNullOrWhiteSpace(body.InvoiceNumber) || string.IsNullOrWhiteSpace(body.OrderNumber) ||
                body.Amount < 0 || string.IsNullOrWhiteSpace(body.Currency) || body.Currency.Length != 3)
            {
                faults.Stats.Increment(MockStats.Names.Rejected400);
                return Results.BadRequest(new { error = "invoiceNumber, orderNumber, a non-negative amount and a 3-letter currency are required." });
            }

            var (record, created) = store.GetOrCreate(key, () =>
            {
                var n = Interlocked.Increment(ref counter);
                return new InvoiceRecord($"GL-{n:D8}", body.InvoiceNumber!, body.OrderNumber!, body.Amount, body.Currency!.ToUpperInvariant(),
                    body.OrderDate, time.GetUtcNow().UtcDateTime);
            });
            faults.Stats.Increment(created ? MockStats.Names.RecordsCreated : MockStats.Names.IdempotentReplays);

            if (faults.Roll(faults.Settings.BadPayloadRate))
            {
                faults.Stats.Increment(MockStats.Names.BadPayloadsInjected);
                return Results.Text("<html><body>502 Bad Gateway</body></html>", "application/json", statusCode: 200);
            }

            var ack = new InvoiceAck(record.AccountingId);
            return created ? Results.Created($"/api/invoices/{record.AccountingId}", ack) : Results.Ok(ack);
        });

        app.MapGet("/api/invoices", (DateOnly date, int? page, int? pageSize, IdempotentRecordStore<InvoiceRecord> store) =>
        {
            var all = store.Where(r => DateOnly.FromDateTime(r.OrderDate) == date)
                .Select(r => new { r.AccountingId, r.InvoiceNumber, r.OrderNumber, r.Amount, r.OrderDate })
                .ToList();
            return Results.Ok(MockHost.Paginate(all, page ?? 1, pageSize ?? 1000));
        });

        app.MapGet("/_admin/count", (IdempotentRecordStore<InvoiceRecord> store) => Results.Ok(new { count = store.Count }));

        app.MapPost("/_admin/tamper", (TamperRequest request, IdempotentRecordStore<InvoiceRecord> store, FaultInjector faults) =>
        {
            var candidates = store.Where(r => request.Date is null || DateOnly.FromDateTime(r.OrderDate) == request.Date);
            try
            {
                var (delete, duplicate, amount) = TamperPicker.Pick(candidates, request, faults);
                foreach (var r in delete) store.Remove(r);
                foreach (var r in duplicate) store.Add(r with { AccountingId = r.AccountingId + "-DUP" });
                var changes = new List<AmountChange>();
                foreach (var r in amount)
                {
                    // A manual journal adjustment: off by between 1.00 and 50.00.
                    var delta = 1m + faults.Next(4900) / 100m;
                    var updated = r with { Amount = r.Amount + delta };
                    store.Replace(r, updated);
                    changes.Add(new AmountChange(r.InvoiceNumber, r.Amount, updated.Amount));
                }
                return Results.Ok(new TamperResult(delete.Select(r => r.InvoiceNumber).ToList(), duplicate.Select(r => r.InvoiceNumber).ToList(), changes));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/_admin/reset", (IdempotentRecordStore<InvoiceRecord> store, FaultInjector faults) =>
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
    public static void Main(string[] args) => AccountingMockApp.Create(args).Run();
}
