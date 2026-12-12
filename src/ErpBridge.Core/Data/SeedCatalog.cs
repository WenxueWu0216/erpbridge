using System.Globalization;

namespace ErpBridge.Core.Data;

/// <summary>
/// Deterministic demo data. The store mock carries its own copy of the same catalog,
/// the way a real web shop holds a copy of the product master.
/// </summary>
public static class SeedCatalog
{
    private static readonly string[] Families = { "Bearing", "Valve", "Sensor", "Bracket", "Pump", "Filter", "Gasket", "Relay", "Coupling", "Hose" };
    private static readonly string[] Grades = { "Standard", "Heavy-Duty", "Compact", "Industrial", "Marine" };

    public sealed record ProductSeed(string Sku, string Name, decimal UnitPrice, decimal WeightKg);

    public sealed record CustomerSeed(string CustomerNumber, string Name, string Email);

    public static IReadOnlyList<ProductSeed> Products { get; } = BuildProducts();

    public static IReadOnlyList<CustomerSeed> Customers { get; } = BuildCustomers();

    private static List<ProductSeed> BuildProducts()
    {
        var list = new List<ProductSeed>();
        for (var i = 0; i < 50; i++)
        {
            var family = Families[i % Families.Length];
            var grade = Grades[i / Families.Length % Grades.Length];
            var price = Math.Round(9.5m + (i * 7.35m % 240m), 2);
            var weight = Math.Round(0.2m + (i % 9) * 0.45m, 3);
            list.Add(new ProductSeed($"SKU-{1001 + i}", $"{grade} {family}", price, weight));
        }
        return list;
    }

    private static List<CustomerSeed> BuildCustomers()
    {
        string[] first = { "Avery", "Jordan", "Riley", "Morgan", "Casey", "Taylor", "Quinn", "Reese", "Skyler", "Drew" };
        string[] last = { "Holt", "Nguyen", "Patel", "Garcia", "Okafor", "Schmidt", "Rossi", "Kim", "Silva", "Brooks" };
        var list = new List<CustomerSeed>();
        for (var i = 0; i < 50; i++)
        {
            var name = $"{first[i % first.Length]} {last[i * 3 % last.Length]}";
            var email = $"customer{(i + 1).ToString("000", CultureInfo.InvariantCulture)}@example.com";
            list.Add(new CustomerSeed($"C-{10001 + i}", name, email));
        }
        return list;
    }
}
