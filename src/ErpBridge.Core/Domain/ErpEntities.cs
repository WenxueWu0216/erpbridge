namespace ErpBridge.Core.Domain;

// Mock ERP tables (schema "erp"). These stand in for the company's existing ERP database.

public class Customer
{
    public int Id { get; set; }
    public string CustomerNumber { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

public class Product
{
    public int Id { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public decimal WeightKg { get; set; }
    public bool IsActive { get; set; } = true;
}

public class InventoryItem
{
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public int QuantityOnHand { get; set; }
    public int QuantityReserved { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public enum OrderStatus
{
    /// <summary>Imported and stock reserved; shipment and invoice queued for the external systems.</summary>
    Allocated,
    /// <summary>Imported but not enough stock to allocate; needs a person to look at it.</summary>
    OnHold,
    /// <summary>Shipment accepted by the carrier and invoice posted to accounting.</summary>
    Completed
}

public class Order
{
    public int Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public string ExternalOrderId { get; set; } = string.Empty;
    public string SourceSystem { get; set; } = "STORE";
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    /// <summary>When the order was placed in the source system (UTC).</summary>
    public DateTime OrderDate { get; set; }
    public DateTime ImportedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public OrderStatus Status { get; set; }
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "USD";
    public List<OrderLine> Lines { get; set; } = new();
}

public class OrderLine
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public int LineNumber { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineTotal { get; set; }
}

public enum ShipmentStatus { Pending, Sent }

public class Shipment
{
    public int Id { get; set; }
    public string ShipmentNumber { get; set; } = string.Empty;
    public int OrderId { get; set; }
    public Order? Order { get; set; }
    public ShipmentStatus Status { get; set; }
    public string? ExternalShipmentId { get; set; }
    public string? TrackingNumber { get; set; }
    public string? Carrier { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
}

public enum InvoiceStatus { Pending, Posted }

public class Invoice
{
    public int Id { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public int OrderId { get; set; }
    public Order? Order { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public InvoiceStatus Status { get; set; }
    public string? ExternalInvoiceId { get; set; }
    public DateTime IssuedAt { get; set; }
    public DateTime? PostedAt { get; set; }
}
