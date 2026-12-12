using ErpBridge.Core.External;

namespace ErpBridge.Core.Sync;

/// <summary>
/// Checks an incoming store order before it touches the ERP. A payload that fails here is not retried:
/// it goes straight to the dead-letter table with the reasons attached.
/// </summary>
public static class StoreOrderValidator
{
    public const decimal TotalTolerance = 0.01m;

    public static IReadOnlyList<string> Validate(StoreOrderDto order, IReadOnlySet<string> knownSkus)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(order.OrderId)) errors.Add("OrderId is missing.");
        if (order.CreatedAt == default) errors.Add("CreatedAt is missing.");

        if (order.Customer is null) errors.Add("Customer is missing.");
        else
        {
            if (string.IsNullOrWhiteSpace(order.Customer.Email) || !order.Customer.Email.Contains('@', StringComparison.Ordinal))
                errors.Add("Customer email is missing or invalid.");
            if (string.IsNullOrWhiteSpace(order.Customer.Name)) errors.Add("Customer name is missing.");
        }

        if (string.IsNullOrWhiteSpace(order.Currency) || order.Currency.Length != 3) errors.Add("Currency must be a 3-letter code.");

        if (order.Lines is null || order.Lines.Count == 0)
        {
            errors.Add("Order has no lines.");
            return errors;
        }

        for (var i = 0; i < order.Lines.Count; i++)
        {
            var line = order.Lines[i];
            var n = i + 1;
            if (string.IsNullOrWhiteSpace(line.Sku)) errors.Add($"Line {n}: SKU is missing.");
            else if (!knownSkus.Contains(line.Sku)) errors.Add($"Line {n}: unknown SKU '{line.Sku}'.");
            if (line.Quantity <= 0) errors.Add($"Line {n}: quantity must be positive (was {line.Quantity}).");
            if (line.UnitPrice < 0) errors.Add($"Line {n}: unit price is negative.");
        }

        var computed = order.Lines.Sum(l => l.Quantity * l.UnitPrice);
        if (Math.Abs(computed - order.Total) > TotalTolerance)
            errors.Add($"Order total {order.Total:0.00} does not match the sum of its lines {computed:0.00}.");

        return errors;
    }
}
