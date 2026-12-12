using ErpBridge.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Core.Data;

/// <summary>
/// One context over three schemas: "erp" (the mock ERP), "sync" (integration state) and "app" (users, audit, reconciliation).
/// Mapping uses only provider-neutral features so the same model runs on SQL Server and PostgreSQL.
/// </summary>
public class ErpDbContext : DbContext
{
    public ErpDbContext(DbContextOptions<ErpDbContext> options) : base(options) { }

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<InventoryItem> Inventory => Set<InventoryItem>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<Invoice> Invoices => Set<Invoice>();

    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<DeadLetter> DeadLetters => Set<DeadLetter>();
    public DbSet<SyncLogEntry> SyncLog => Set<SyncLogEntry>();
    public DbSet<SyncCheckpoint> Checkpoints => Set<SyncCheckpoint>();
    public DbSet<SyncChannelState> ChannelStates => Set<SyncChannelState>();

    public DbSet<ReconciliationRun> ReconciliationRuns => Set<ReconciliationRun>();
    public DbSet<ReconciliationMismatch> ReconciliationMismatches => Set<ReconciliationMismatch>();

    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Every timestamp in the system is UTC. SQL Server's datetime2 does not store a kind, so stamp it on read.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var b = modelBuilder;
        ConfigureErp(b);
        ConfigureSync(b);
        ConfigureApp(b);
    }

    private static void ConfigureErp(ModelBuilder b)
    {
        b.Entity<Customer>(e =>
        {
            e.ToTable("Customers", "erp");
            e.Property(x => x.CustomerNumber).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Email).HasMaxLength(256).IsRequired();
            e.HasIndex(x => x.CustomerNumber).IsUnique();
            e.HasIndex(x => x.Email).IsUnique();
        });

        b.Entity<Product>(e =>
        {
            e.ToTable("Products", "erp");
            e.Property(x => x.Sku).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.UnitPrice).HasPrecision(18, 2);
            e.Property(x => x.WeightKg).HasPrecision(10, 3);
            e.HasIndex(x => x.Sku).IsUnique();
        });

        b.Entity<InventoryItem>(e =>
        {
            e.ToTable("Inventory", "erp");
            e.HasKey(x => x.ProductId);
            e.HasOne(x => x.Product).WithOne().HasForeignKey<InventoryItem>(x => x.ProductId);
        });

        b.Entity<Order>(e =>
        {
            e.ToTable("Orders", "erp");
            e.Property(x => x.OrderNumber).HasMaxLength(40).IsRequired();
            e.Property(x => x.ExternalOrderId).HasMaxLength(40).IsRequired();
            e.Property(x => x.SourceSystem).HasMaxLength(16).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.TotalAmount).HasPrecision(18, 2);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => x.OrderNumber).IsUnique();
            // Second line of defence against duplicates, behind the idempotency key.
            e.HasIndex(x => new { x.SourceSystem, x.ExternalOrderId }).IsUnique();
            e.HasIndex(x => x.OrderDate);
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OrderLine>(e =>
        {
            e.ToTable("OrderLines", "erp");
            e.Property(x => x.UnitPrice).HasPrecision(18, 2);
            e.Property(x => x.LineTotal).HasPrecision(18, 2);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Shipment>(e =>
        {
            e.ToTable("Shipments", "erp");
            e.Property(x => x.ShipmentNumber).HasMaxLength(40).IsRequired();
            e.Property(x => x.ExternalShipmentId).HasMaxLength(64);
            e.Property(x => x.TrackingNumber).HasMaxLength(64);
            e.Property(x => x.Carrier).HasMaxLength(32);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => x.ShipmentNumber).IsUnique();
            e.HasIndex(x => x.OrderId);
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Invoice>(e =>
        {
            e.ToTable("Invoices", "erp");
            e.Property(x => x.InvoiceNumber).HasMaxLength(40).IsRequired();
            e.Property(x => x.ExternalInvoiceId).HasMaxLength(64);
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => x.InvoiceNumber).IsUnique();
            e.HasIndex(x => x.OrderId);
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureSync(ModelBuilder b)
    {
        b.Entity<ProcessedMessage>(e =>
        {
            e.ToTable("ProcessedMessages", "sync");
            e.HasKey(x => x.IdempotencyKey);
            e.Property(x => x.IdempotencyKey).HasMaxLength(200);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.EntityRef).HasMaxLength(64);
        });

        b.Entity<OutboxMessage>(e =>
        {
            e.ToTable("OutboxMessages", "sync");
            e.Property(x => x.MessageType).HasMaxLength(64).IsRequired();
            e.Property(x => x.Target).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.AggregateRef).HasMaxLength(64).IsRequired();
            e.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            e.HasIndex(x => x.OrderId);
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<DeadLetter>(e =>
        {
            e.ToTable("DeadLetters", "sync");
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.System).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.MessageType).HasMaxLength(64).IsRequired();
            e.Property(x => x.EntityKey).HasMaxLength(64).IsRequired();
            e.Property(x => x.Reason).HasMaxLength(32).IsRequired();
            e.Property(x => x.Error).HasMaxLength(2000);
            e.Property(x => x.LastReplayedBy).HasMaxLength(64);
            e.Property(x => x.ResolvedBy).HasMaxLength(64);
            e.Property(x => x.ResolutionNote).HasMaxLength(500);
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.HasIndex(x => new { x.Status, x.Direction });
            e.HasIndex(x => x.EntityKey);
        });

        b.Entity<SyncLogEntry>(e =>
        {
            e.ToTable("SyncLog", "sync");
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.System).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Operation).HasMaxLength(64).IsRequired();
            e.Property(x => x.EntityKey).HasMaxLength(64).IsRequired();
            e.Property(x => x.Message).HasMaxLength(1000);
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => new { x.System, x.Outcome, x.Timestamp });
            e.HasIndex(x => x.EntityKey);
        });

        b.Entity<SyncCheckpoint>(e =>
        {
            e.ToTable("Checkpoints", "sync");
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Value).HasMaxLength(200);
        });

        b.Entity<SyncChannelState>(e =>
        {
            e.ToTable("ChannelStates", "sync");
            e.HasKey(x => x.Channel);
            e.Property(x => x.Channel).HasMaxLength(32);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
        });
    }

    private static void ConfigureApp(ModelBuilder b)
    {
        b.Entity<ReconciliationRun>(e =>
        {
            e.ToTable("ReconciliationRuns", "app");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.TriggeredBy).HasMaxLength(64);
            e.Property(x => x.Error).HasMaxLength(2000);
            e.HasIndex(x => x.BusinessDate);
            e.HasMany(x => x.Mismatches).WithOne().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ReconciliationMismatch>(e =>
        {
            e.ToTable("ReconciliationMismatches", "app");
            e.Property(x => x.System).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.EntityType).HasMaxLength(32);
            e.Property(x => x.EntityKey).HasMaxLength(64);
            e.Property(x => x.ErpValue).HasMaxLength(200);
            e.Property(x => x.ExternalValue).HasMaxLength(200);
            e.Property(x => x.Details).HasMaxLength(1000);
            e.HasIndex(x => new { x.RunId, x.Type });
        });

        b.Entity<AppUser>(e =>
        {
            e.ToTable("Users", "app");
            e.Property(x => x.Username).HasMaxLength(64).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(128).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(256).IsRequired();
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => x.Username).IsUnique();
        });

        b.Entity<AuditEntry>(e =>
        {
            e.ToTable("AuditLog", "app");
            e.Property(x => x.Username).HasMaxLength(64).IsRequired();
            e.Property(x => x.Action).HasMaxLength(64).IsRequired();
            e.Property(x => x.EntityType).HasMaxLength(64).IsRequired();
            e.Property(x => x.EntityId).HasMaxLength(64);
            e.Property(x => x.Details).HasMaxLength(2000);
            e.Property(x => x.IpAddress).HasMaxLength(64);
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.Username);
        });
    }
}
