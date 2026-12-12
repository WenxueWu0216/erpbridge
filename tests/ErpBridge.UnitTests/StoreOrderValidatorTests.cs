using ErpBridge.Core.External;
using ErpBridge.Core.Sync;

namespace ErpBridge.UnitTests;

public class StoreOrderValidatorTests
{
    private static readonly IReadOnlySet<string> Skus = new HashSet<string> { "SKU-1001", "SKU-1002" };

    private static StoreOrderDto Valid() => new(1, "SO-1", new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
        new StoreCustomerDto("a@example.com", "Ann"),
        new List<StoreOrderLineDto> { new("SKU-1001", 2, 10m), new("SKU-1002", 1, 5.5m) }, 25.5m, "USD");

    [Fact]
    public void A_well_formed_order_passes()
    {
        Assert.Empty(StoreOrderValidator.Validate(Valid(), Skus));
    }

    [Fact]
    public void Missing_customer_email_is_rejected()
    {
        var order = Valid() with { Customer = new StoreCustomerDto(null, "Ann") };
        Assert.Contains(StoreOrderValidator.Validate(order, Skus), e => e.Contains("email", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Negative_quantity_is_rejected()
    {
        var order = Valid();
        order.Lines![0] = order.Lines[0] with { Quantity = -2 };
        var errors = StoreOrderValidator.Validate(order with { Total = order.Lines.Sum(l => l.Quantity * l.UnitPrice) }, Skus);
        Assert.Contains(errors, e => e.Contains("quantity must be positive", StringComparison.Ordinal));
    }

    [Fact]
    public void Unknown_sku_is_rejected()
    {
        var order = Valid();
        order.Lines![1] = order.Lines[1] with { Sku = "SKU-9999" };
        Assert.Contains(StoreOrderValidator.Validate(order, Skus), e => e.Contains("unknown SKU 'SKU-9999'", StringComparison.Ordinal));
    }

    [Fact]
    public void Total_that_does_not_match_the_lines_is_rejected()
    {
        var errors = StoreOrderValidator.Validate(Valid() with { Total = 35.5m }, Skus);
        Assert.Contains(errors, e => e.Contains("does not match", StringComparison.Ordinal));
    }

    [Fact]
    public void Rounding_within_one_cent_is_tolerated()
    {
        Assert.Empty(StoreOrderValidator.Validate(Valid() with { Total = 25.505m }, Skus));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("US")]
    public void Currency_must_be_a_three_letter_code(string? currency)
    {
        Assert.Contains(StoreOrderValidator.Validate(Valid() with { Currency = currency }, Skus), e => e.Contains("Currency", StringComparison.Ordinal));
    }

    [Fact]
    public void Order_without_lines_is_rejected()
    {
        Assert.Contains(StoreOrderValidator.Validate(Valid() with { Lines = new() }, Skus), e => e.Contains("no lines", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_order_id_is_rejected()
    {
        Assert.Contains(StoreOrderValidator.Validate(Valid() with { OrderId = " " }, Skus), e => e.Contains("OrderId", StringComparison.Ordinal));
    }
}
