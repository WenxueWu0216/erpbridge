using ErpBridge.Core.Domain;
using ErpBridge.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ErpBridge.Core.Data;

public sealed class SeedUsersOptions
{
    public const string Section = "SeedUsers";

    public string AdminPassword { get; set; } = "Admin#2026";
    public string OperatorPassword { get; set; } = "Operator#2026";
    public string ViewerPassword { get; set; } = "Viewer#2026";
}

public static class DbInitializer
{
    /// <summary>Applies pending migrations and seeds reference data. Safe to run on every start.</summary>
    public static async Task InitializeAsync(ErpDbContext db, SeedUsersOptions users, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var now = time.GetUtcNow().UtcDateTime;

        if (!await db.Products.AnyAsync(ct).ConfigureAwait(false))
        {
            foreach (var p in SeedCatalog.Products)
                db.Products.Add(new Product { Sku = p.Sku, Name = p.Name, UnitPrice = p.UnitPrice, WeightKg = p.WeightKg, IsActive = true });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            foreach (var product in await db.Products.ToListAsync(ct).ConfigureAwait(false))
                db.Inventory.Add(new InventoryItem { ProductId = product.Id, QuantityOnHand = 1_000_000, QuantityReserved = 0, UpdatedAt = now });

            foreach (var c in SeedCatalog.Customers)
                db.Customers.Add(new Customer { CustomerNumber = c.CustomerNumber, Name = c.Name, Email = c.Email, CreatedAt = now });

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            logger.LogInformation("Seeded {Products} products and {Customers} customers", SeedCatalog.Products.Count, SeedCatalog.Customers.Count);
        }

        if (!await db.Users.AnyAsync(ct).ConfigureAwait(false))
        {
            db.Users.AddRange(
                new AppUser { Username = "admin", DisplayName = "Alex Admin", Role = UserRole.Admin, PasswordHash = PasswordHasher.Hash(users.AdminPassword), CreatedAt = now },
                new AppUser { Username = "operator", DisplayName = "Olivia Operator", Role = UserRole.Operator, PasswordHash = PasswordHasher.Hash(users.OperatorPassword), CreatedAt = now },
                new AppUser { Username = "viewer", DisplayName = "Victor Viewer", Role = UserRole.Viewer, PasswordHash = PasswordHasher.Hash(users.ViewerPassword), CreatedAt = now });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        foreach (var channel in SyncChannels.All)
        {
            if (!await db.ChannelStates.AnyAsync(c => c.Channel == channel, ct).ConfigureAwait(false))
                db.ChannelStates.Add(new SyncChannelState { Channel = channel, IsPaused = false, UpdatedAt = now, UpdatedBy = "system" });
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
