using ErpBridge.Core.Domain;
using Microsoft.Extensions.Options;

namespace ErpBridge.Core.External;

public interface IStoreClient
{
    Task<StoreOrderPage> GetOrdersAsync(long afterSequence, int limit, CancellationToken ct);
    Task<StoreOrderDto> GetOrderAsync(string orderId, CancellationToken ct);
    Task<List<StoreOrderDto>> ListOrdersForDateAsync(DateOnly date, int pageSize, CancellationToken ct);
}

public interface IShippingClient
{
    Task<ShipmentAck> CreateShipmentAsync(CreateShipmentRequest request, string idempotencyKey, CancellationToken ct);
    Task<List<ExternalShipmentRecord>> ListShipmentsForDateAsync(DateOnly date, int pageSize, CancellationToken ct);
}

public interface IAccountingClient
{
    Task<InvoiceAck> PostInvoiceAsync(PostInvoiceRequest request, string idempotencyKey, CancellationToken ct);
    Task<List<ExternalInvoiceRecord>> ListInvoicesForDateAsync(DateOnly date, int pageSize, CancellationToken ct);
}

public sealed class StoreClient : ExternalApiClient, IStoreClient
{
    public StoreClient(HttpClient http, IOptions<ExternalSystemsOptions> options)
        : base(http, ExternalSystem.Store, TimeSpan.FromMilliseconds(options.Value.RequestTimeoutMs)) { }

    public Task<StoreOrderPage> GetOrdersAsync(long afterSequence, int limit, CancellationToken ct) =>
        SendAsync<StoreOrderPage>(() => new HttpRequestMessage(HttpMethod.Get, $"/api/orders?afterSequence={afterSequence}&limit={limit}"), ct);

    public Task<StoreOrderDto> GetOrderAsync(string orderId, CancellationToken ct) =>
        SendAsync<StoreOrderDto>(() => new HttpRequestMessage(HttpMethod.Get, $"/api/orders/{Uri.EscapeDataString(orderId)}"), ct);

    public Task<List<StoreOrderDto>> ListOrdersForDateAsync(DateOnly date, int pageSize, CancellationToken ct) =>
        GetAllPagesAsync<StoreOrderDto>($"/api/orders/by-date?date={date:yyyy-MM-dd}", pageSize, ct);
}

public sealed class ShippingClient : ExternalApiClient, IShippingClient
{
    public ShippingClient(HttpClient http, IOptions<ExternalSystemsOptions> options)
        : base(http, ExternalSystem.Shipping, TimeSpan.FromMilliseconds(options.Value.RequestTimeoutMs)) { }

    public Task<ShipmentAck> CreateShipmentAsync(CreateShipmentRequest request, string idempotencyKey, CancellationToken ct) =>
        SendAsync<ShipmentAck>(() => PostJson("/api/shipments", request, idempotencyKey), ct);

    public Task<List<ExternalShipmentRecord>> ListShipmentsForDateAsync(DateOnly date, int pageSize, CancellationToken ct) =>
        GetAllPagesAsync<ExternalShipmentRecord>($"/api/shipments?date={date:yyyy-MM-dd}", pageSize, ct);
}

public sealed class AccountingClient : ExternalApiClient, IAccountingClient
{
    public AccountingClient(HttpClient http, IOptions<ExternalSystemsOptions> options)
        : base(http, ExternalSystem.Accounting, TimeSpan.FromMilliseconds(options.Value.RequestTimeoutMs)) { }

    public Task<InvoiceAck> PostInvoiceAsync(PostInvoiceRequest request, string idempotencyKey, CancellationToken ct) =>
        SendAsync<InvoiceAck>(() => PostJson("/api/invoices", request, idempotencyKey), ct);

    public Task<List<ExternalInvoiceRecord>> ListInvoicesForDateAsync(DateOnly date, int pageSize, CancellationToken ct) =>
        GetAllPagesAsync<ExternalInvoiceRecord>($"/api/invoices?date={date:yyyy-MM-dd}", pageSize, ct);
}
