using ErpBridge.Mocks.Common;

namespace ErpBridge.Mocks.Store;

/// <summary>Mock web shop. Exposes an order feed the ERP pulls from.</summary>
public static class StoreMockApp
{
    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = MockHost.CreateBuilder(args, configure);
        builder.Services.Configure<StoreMockOptions>(builder.Configuration.GetSection("Store"));
        builder.Services.AddSingleton<StoreOrderBook>();
        builder.Services.AddHostedService<AutoOrderGenerator>();

        var app = builder.Build();
        app.UseMockDefaults("store");

        // Feed of new orders after a cursor. This is where bad payloads and duplicate deliveries are injected.
        app.MapGet("/api/orders", (long? afterSequence, int? limit, StoreOrderBook book, FaultInjector faults) =>
        {
            var after = afterSequence ?? 0;
            var orders = book.After(after, Math.Clamp(limit ?? 100, 1, 1000));
            var items = new List<StoreOrder>(orders.Count + 4);
            var settings = faults.Settings;
            foreach (var order in orders)
            {
                if (faults.Roll(settings.BadPayloadRate))
                {
                    faults.Stats.Increment(MockStats.Names.BadPayloadsInjected);
                    items.Add(StoreOrderBook.Corrupt(order, faults));
                }
                else
                {
                    items.Add(order);
                }

                if (faults.Roll(settings.DuplicateRate))
                {
                    faults.Stats.Increment(MockStats.Names.DuplicatesInjected);
                    items.Add(order);
                }
            }
            faults.Stats.Increment("feed.ordersDelivered", items.Count);
            var next = orders.Count == 0 ? after : orders[^1].Sequence;
            return Results.Ok(new StoreOrderPage(items, next));
        });

        app.MapGet("/api/orders/by-date", (DateOnly date, int? page, int? pageSize, StoreOrderBook book) =>
            Results.Ok(MockHost.Paginate(book.ForDate(date), page ?? 1, pageSize ?? 1000)));

        // Single order lookup, used by replay. Subject to the same bad-payload rate as the feed.
        app.MapGet("/api/orders/{orderId}", (string orderId, StoreOrderBook book, FaultInjector faults) =>
        {
            var order = book.Find(orderId);
            if (order is null) return Results.NotFound(new { error = $"Order {orderId} not found." });
            if (faults.Roll(faults.Settings.BadPayloadRate))
            {
                faults.Stats.Increment(MockStats.Names.BadPayloadsInjected);
                return Results.Ok(StoreOrderBook.Corrupt(order, faults));
            }
            return Results.Ok(order);
        });

        app.MapPost("/_admin/orders/generate", (GenerateRequest request, StoreOrderBook book, FaultInjector faults) =>
        {
            if (request.Count is < 1 or > 100_000) return Results.BadRequest(new { error = "count must be between 1 and 100000." });
            var result = book.Generate(request.Count);
            faults.Stats.Increment("orders.generated", result.Count);
            return Results.Ok(result);
        });

        app.MapGet("/_admin/orders/count", (StoreOrderBook book) => Results.Ok(new { count = book.Count }));

        app.MapPost("/_admin/reset", (StoreOrderBook book, FaultInjector faults) =>
        {
            book.Reset();
            faults.Stats.Reset();
            return Results.NoContent();
        });

        return app;
    }
}

public static class Program
{
    public static void Main(string[] args) => StoreMockApp.Create(args).Run();
}
