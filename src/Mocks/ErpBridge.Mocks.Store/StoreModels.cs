namespace ErpBridge.Mocks.Store;

public sealed record StoreCustomer(string? Email, string? Name);

public sealed record StoreOrderLine(string? Sku, int Quantity, decimal UnitPrice);

public sealed record StoreOrder(long Sequence, string OrderId, DateTime CreatedAt, StoreCustomer Customer, List<StoreOrderLine> Lines, decimal Total, string Currency);

public sealed record StoreOrderPage(List<StoreOrder> Items, long NextSequence);

public sealed record GenerateRequest(int Count);

public sealed record GenerateResult(int Count, long FirstSequence, long LastSequence, List<string> OrderIds);

/// <summary>The web shop's copy of the product master: same SKUs and prices as the ERP seed.</summary>
public static class StoreCatalog
{
    private static readonly string[] Families = { "Bearing", "Valve", "Sensor", "Bracket", "Pump", "Filter", "Gasket", "Relay", "Coupling", "Hose" };

    public static IReadOnlyList<(string Sku, decimal Price)> Products { get; } =
        Enumerable.Range(0, 50).Select(i => ($"SKU-{1001 + i}", Math.Round(9.5m + (i * 7.35m % 240m), 2))).ToList();

    public static int FamilyCount => Families.Length;

    /// <summary>200 shoppers; the first 50 already exist in the ERP, the rest are new and get created on import.</summary>
    public static IReadOnlyList<StoreCustomer> Customers { get; } = Enumerable.Range(1, 200)
        .Select(i => new StoreCustomer($"customer{i:000}@example.com", $"Shopper {i:000}"))
        .ToList();
}
