using System.Globalization;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CoopMarket.Web.Pages.Orders;

/// <summary>The words for orders and invoices.</summary>
public static class OrderWords
{
    public static string Describe(OrderStatus status) => status switch
    {
        OrderStatus.Placed => "Placed",
        OrderStatus.Processing => "Being prepared",
        OrderStatus.Dispatched => "Sent",
        OrderStatus.Delivered => "Delivered",
        OrderStatus.Cancelled => "Cancelled",
        OrderStatus.Completed => "Completed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    public static string Describe(InvoiceStatus status) => status switch
    {
        InvoiceStatus.Unpaid => "Unpaid",
        InvoiceStatus.Void => "Void",
        InvoiceStatus.PartlyPaid => "Partly paid",
        InvoiceStatus.Paid => "Paid",
        InvoiceStatus.Overdue => "Overdue",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    public static string Describe(PaymentMethod method) => method switch
    {
        PaymentMethod.BankTransfer => "Bank transfer",
        PaymentMethod.Card => "Card",
        PaymentMethod.Cash => "Cash",
        PaymentMethod.Cheque => "Cheque",
        PaymentMethod.Other => "Other",
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, null)
    };

    public static string Describe(RatingTopic topic) => topic switch
    {
        RatingTopic.Goods => "Quality of the products",
        RatingTopic.Delivery => "Delivery or collection",
        RatingTopic.Communication => "Communication",
        RatingTopic.Payment => "Payment",
        _ => throw new ArgumentOutOfRangeException(nameof(topic), topic, null)
    };

    /// <summary>Such as "Pay Market farm for order 1002".</summary>
    public static string Describe(PendingOrderDto pending) => pending.Task switch
    {
        OrderTask.Pay => $"Pay {pending.Order.OtherName} for order {pending.Order.Number}",
        OrderTask.Answer => $"Answer {pending.Order.OtherName} about a problem with order {pending.Order.Number}",
        OrderTask.Send => $"Get order {pending.Order.Number} ready for {pending.Order.OtherName}",
        OrderTask.Confirm => $"Say whether order {pending.Order.Number} from {pending.Order.OtherName} arrived well",
        _ => throw new ArgumentOutOfRangeException(nameof(pending), pending.Task, null)
    };

    /// <summary>Such as "12% more than by this day last month".</summary>
    public static string DescribeChange(decimal revenue, decimal before)
    {
        if (before <= 0)
            return revenue == 0 ? "No sales yet this month." : "You had no sales by this day last month.";
        decimal percent = decimal.Round((revenue - before) / before * 100, MidpointRounding.AwayFromZero);
        return percent == 0
            ? "About the same as by this day last month."
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(percent):N0}% {(percent > 0 ? "more" : "less")} than by this day last month.");
    }

    /// <summary>Such as "4.5 out of 5 (2 ratings)".</summary>
    public static string Describe(RatingSummaryDto? rating) => rating is null
        ? "Not yet rated"
        : $"{rating.Average.ToString("0.0", CultureInfo.InvariantCulture)} out of 5 ({rating.Count} {(rating.Count == 1 ? "rating" : "ratings")})";

    /// <summary>The ratings that both sides of an order can give, best first.</summary>
    public static IEnumerable<SelectListItem> Stars { get; } =
        [.. Requests.DetailsModel.Ratings.Select(rating => new SelectListItem(rating.Name, rating.Rating.ToString(CultureInfo.InvariantCulture)))];

    public static IEnumerable<SelectListItem> PaymentMethods { get; } =
        [.. Enum.GetValues<PaymentMethod>().Select(method => new SelectListItem(Describe(method), method.ToString()))];

    /// <param name="status">What happened to the order.</param>
    /// <param name="collects">Whether the buyer collects it.</param>
    public static string Describe(OrderStatus status, bool collects) => (status, collects) switch
    {
        (OrderStatus.Dispatched, true) => "Ready to collect",
        (OrderStatus.Delivered, true) => "Collected",
        _ => Describe(status)
    };

    /// <summary>How long is left to pay, or how long ago that should have been. Null when nothing has to be paid.</summary>
    /// <param name="today">Today in Ireland.</param>
    public static string? DescribeDue(OrderSummaryDto order, DateOnly today)
    {
        if (order.InvoiceStatus is InvoiceStatus.Paid or InvoiceStatus.Void)
            return null;
        if (order.IsDisputed)
            return "paused while there is a dispute";
        int days = order.DueOn.DayNumber - today.DayNumber;
        return days switch
        {
            0 => "due today",
            1 => "due tomorrow",
            > 1 => $"due in {days} days",
            -1 => "1 day late",
            _ => $"{-days} days late"
        };
    }

    /// <summary>Such as "INV-000012". Each seller has their own numbers.</summary>
    public static string InvoiceNumber(int number) => $"INV-{number:D6}";

    /// <summary>Such as "CN-000003". Each seller has their own numbers.</summary>
    public static string CreditNoteNumber(int number) => $"CN-{number:D6}";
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
