namespace ErpBridge.Core.External;

// Wire formats of the three external systems, as ERPBridge sees them.
// They are declared here rather than shared with the mocks on purpose: in real life these
// contracts belong to other teams and vendors.

public sealed record StoreCustomerDto(string? Email, string? Name);

public sealed record StoreOrderLineDto(string? Sku, int Quantity, decimal UnitPrice);

public sealed record StoreOrderDto(
    long Sequence,
    string? OrderId,
    DateTime CreatedAt,
    StoreCustomerDto? Customer,
    List<StoreOrderLineDto>? Lines,
    decimal Total,
    string? Currency);

public sealed record StoreOrderPage(List<StoreOrderDto> Items, long NextSequence);

public sealed record ShipmentLineDto(string Sku, int Quantity);

public sealed record CreateShipmentRequest(
    string ShipmentNumber,
    string OrderNumber,
    string ExternalOrderId,
    DateTime OrderDate,
    string CustomerName,
    string CustomerEmail,
    decimal TotalWeightKg,
    List<ShipmentLineDto> Lines);

public sealed record ShipmentAck(string ShipmentId, string TrackingNumber, string Carrier);

public sealed record PostInvoiceRequest(
    string InvoiceNumber,
    string OrderNumber,
    string ExternalOrderId,
    DateTime OrderDate,
    string CustomerEmail,
    decimal Amount,
    string Currency,
    DateTime IssuedAt);

public sealed record InvoiceAck(string AccountingId);

public sealed record ExternalShipmentRecord(string ShipmentId, string ShipmentNumber, string OrderNumber, DateTime OrderDate);

public sealed record ExternalInvoiceRecord(string AccountingId, string InvoiceNumber, string OrderNumber, decimal Amount, DateTime OrderDate);

public sealed record ListPage<T>(List<T> Items, int Total, int Page, int PageSize);
