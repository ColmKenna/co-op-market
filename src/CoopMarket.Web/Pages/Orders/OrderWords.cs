using CoopMarket.Web.Services;

namespace CoopMarket.Web.Pages.Orders;

/// <summary>The words for orders and invoices.</summary>
public static class OrderWords
{
    public static string Describe(OrderStatus status) => status switch
    {
        OrderStatus.Placed => "Placed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    public static string Describe(InvoiceStatus status) => status switch
    {
        InvoiceStatus.Unpaid => "Unpaid",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    /// <summary>Such as "INV-000012". Each seller has their own numbers.</summary>
    public static string InvoiceNumber(int number) => $"INV-{number:D6}";
}

/// <summary>What <c>_OrderTotals</c> shows.</summary>
public sealed record TotalsView(OrderTotalsDto Totals, bool PricesIncludeVat, bool Collects)
{
    public TotalsView(OrderDto order)
        : this(
            new OrderTotalsDto(order.Goods, order.DeliveryFee, order.Net, order.Vat, order.Total, order.Vats),
            order.PricesIncludeVat, order.DeliverTo is null)
    {
    }
}
