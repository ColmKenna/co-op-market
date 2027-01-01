using System.Linq.Expressions;
using System.Text.Json.Serialization;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Ordering.Data;

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OrderStatus>))]
internal enum OrderStatus
{
    /// <summary>The seller has yet to send it, or to hand it over.</summary>
    Placed = 0,

    /// <summary>The seller is getting it ready.</summary>
    Processing = 1,

    /// <summary>On its way, or ready for the buyer to collect.</summary>
    Dispatched = 2,

    /// <summary>Delivered or collected, as the seller says.</summary>
    Delivered = 3,

    /// <summary>The seller cancelled it before it was sent, or the buyer changed their mind about all of it by then.</summary>
    Cancelled = 4,

    /// <summary>The buyer has it and had time to say that something is wrong.</summary>
    Completed = 5
}

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<InvoiceStatus>))]
internal enum InvoiceStatus
{
    Unpaid = 0,

    /// <summary>The seller took all of it back before anything was paid, or cancelled the order.</summary>
    Void = 1,

    PartlyPaid = 2,

    /// <summary>Nothing is left to pay, after payments and credit notes together.</summary>
    Paid = 3,

    /// <summary>Not paid in full on the day after it was due.</summary>
    Overdue = 4
}

/// <summary>
///     What a buyer ordered from one seller. Names, addresses, prices and VAT are copies from that moment, because an
///     invoice must not change when a profile or a product does.
/// </summary>
internal sealed class Order
{
    public const int ReferenceLimit = 60;
    public const int CourierLimit = 60;
    public const int TrackingLimit = 60;
    public const int ReasonLimit = 500;

    /// <summary>How long after the delivery a buyer can say that something is wrong, or change their mind.</summary>
    public const int DaysAfterDelivery = 14;

    public Guid Id { get; init; }

    /// <summary>What people call it. Numbered by the database, with gaps.</summary>
    public long Number { get; init; }

    /// <summary>Chosen by the checkout page. Orders to several sellers share it, and sending the page twice orders once.</summary>
    public Guid CheckoutId { get; init; }

    /// <summary>Set when generated for a consolidated buying group order.</summary>
    public Guid? GroupOrderId { get; init; }

    public string? GroupName { get; init; }

    public bool IsGroupPurchase => GroupOrderId.HasValue;

    public Guid BusinessId { get; init; }
    public CommerceRole SellerRole { get; init; }
    public Guid BuyerId { get; init; }
    public CommerceRole BuyerRole { get; init; }
    public OrderStatus Status { get; set; }
    public DateTimeOffset PlacedAtUtc { get; init; }

    public required Party Seller { get; init; }
    public required Party Buyer { get; init; }

    /// <summary>Null when the buyer collects it.</summary>
    public DeliveryAddress? DeliverTo { get; init; }

    /// <summary>The buyer's own words for this order, such as a purchase order number.</summary>
    public string? Reference { get; init; }

    /// <summary>The day the buyer would like to have it. The seller didn't promise it.</summary>
    public DateOnly? WishedOn { get; init; }

    public PaymentTerm Term { get; init; }

    /// <summary>Whether the prices on the lines include VAT, which they do for private customers.</summary>
    public bool PricesIncludeVat { get; init; }

    /// <summary>All lines together, with or without VAT like the prices.</summary>
    public decimal Goods { get; init; }

    /// <summary>What the buyer pays for delivery, always with VAT.</summary>
    public decimal DeliveryFee { get; init; }

    /// <summary>Goods and delivery without VAT.</summary>
    public decimal Net { get; init; }

    public decimal Vat { get; init; }
    public decimal Total { get; init; }
    public List<OrderLine> Lines { get; init; } = [];

    /// <summary>One for each VAT rate. None when the seller isn't registered for VAT.</summary>
    public List<OrderVat> Vats { get; init; } = [];

    public Invoice Invoice { get; init; } = null!;
    public List<Payment> Payments { get; init; } = [];
    public List<CreditNote> CreditNotes { get; init; } = [];

    /// <summary>Every status after <see cref="OrderStatus.Placed" />, with its time.</summary>
    public List<OrderStep> Steps { get; init; } = [];

    /// <summary>When it arrives, or from when the buyer can collect it. Set when it is sent.</summary>
    public DateOnly? ExpectedOn { get; set; }

    /// <summary>The day in Ireland on which it arrived.</summary>
    public DateOnly? DeliveredOn { get; set; }

    public Dispute? Dispute { get; set; }
    public List<Withdrawal> Withdrawals { get; init; } = [];

    /// <summary>Only private customers can change their mind.</summary>
    /// <param name="today">Today in Ireland.</param>
    public bool CanWithdraw(DateOnly today) =>
        BuyerRole == CommerceRole.Customer && Status != OrderStatus.Cancelled &&
        (DeliveredOn is not { } day || today <= day.AddDays(DaysAfterDelivery)) && Lines.Any(line => line.CanWithdraw);

    /// <summary>Needs the steps. Null until then.</summary>
    public DateTimeOffset? CompletedAtUtc => Steps.SingleOrDefault(step => step.Status == OrderStatus.Completed)?.AtUtc;

    /// <summary>The last day on which both sides can rate each other. Needs the steps. Null until the order is complete.</summary>
    public DateOnly? RateUntil => CompletedAtUtc is { } completed ? Ireland.Day(completed).AddDays(Rating.DaysToRate) : null;

    public bool CanConfirm => Status is OrderStatus.Dispatched or OrderStatus.Delivered && Dispute is not { IsOpen: true };

    /// <summary>Also while it is on its way, because it may never arrive. There is one dispute for each order.</summary>
    public bool CanDispute => Status is OrderStatus.Dispatched or OrderStatus.Delivered && Dispute is null;

    /// <summary>Finishes the order. A buyer who does this has it, even when the seller never said so.</summary>
    /// <param name="today">Today in Ireland.</param>
    public void Complete(DateTimeOffset now, DateOnly today)
    {
        DeliveredOn ??= today;
        Status = OrderStatus.Completed;
        Steps.Add(new OrderStep { OrderId = Id, Status = OrderStatus.Completed, AtUtc = now });
    }

    public string? Courier { get; set; }
    public string? Tracking { get; set; }

    /// <summary>Why the seller cancelled it.</summary>
    public string? CancelReason { get; set; }

    /// <summary>When the buyer deleted their account. The order stays for the seller's records.</summary>
    public DateTimeOffset? BuyerLeftAtUtc { get; init; }

    /// <summary>When the seller deleted their account. The order stays for the buyer's records.</summary>
    public DateTimeOffset? SellerLeftAtUtc { get; init; }

    public byte[] Version { get; init; } = [];
}

internal sealed class OrderStep
{
    public Guid OrderId { get; init; }
    public OrderStatus Status { get; init; }
    public DateTimeOffset AtUtc { get; init; }
}

/// <summary>A buyer or seller, as the invoice names them.</summary>
internal sealed class Party
{
    public required string Name { get; init; }
    public string? AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    public string? Town { get; init; }
    public string? Postcode { get; init; }
    public string? VatNumber { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
}

internal sealed class DeliveryAddress
{
    public const int NameLimit = 120;
    public const int LineLimit = 120;
    public const int CountyLimit = 32;

    public required string Name { get; init; }
    public required string Phone { get; init; }
    public required string Line1 { get; init; }
    public string? Line2 { get; init; }
    public required string Town { get; init; }
    public required string County { get; init; }
    public string? Postcode { get; init; }
}

internal sealed class OrderLine
{
    public Guid OrderId { get; init; }
    public int Position { get; init; }

    /// <summary>The product may be gone by now.</summary>
    public Guid ProductId { get; init; }

    public required string Name { get; init; }
    public required string Sku { get; init; }
    public required string Unit { get; init; }
    public int Quantity { get; init; }
    public decimal UnitPrice { get; init; }

    /// <summary>In percent. Null when the seller isn't registered for VAT.</summary>
    public decimal? VatRate { get; init; }

    public decimal Total { get; init; }

    /// <summary>The seller said before the sale that private customers can't change their mind about it.</summary>
    public bool IsFinalSale { get; init; }

    /// <summary>Set when the buyer changed their mind about it.</summary>
    public Guid? WithdrawalId { get; set; }

    public bool CanWithdraw => !IsFinalSale && WithdrawalId is null;
}

internal sealed class OrderVat
{
    public Guid OrderId { get; init; }
    public decimal Rate { get; init; }
    public decimal Net { get; init; }
    public decimal Amount { get; init; }
}

/// <summary>Asks the buyer to pay for one order. What it says is on the order.</summary>
internal sealed class Invoice
{
    public const int InstructionsLimit = 500;

    /// <summary>Something is left to pay.</summary>
    public static readonly InvoiceStatus[] OpenStatuses =
        [InvoiceStatus.Unpaid, InvoiceStatus.PartlyPaid, InvoiceStatus.Overdue];

    public static readonly Expression<Func<Invoice, bool>> IsStillOpen = invoice => OpenStatuses.Contains(invoice.Status);

    public Guid OrderId { get; init; }
    public Guid BusinessId { get; init; }
    public Guid BuyerId { get; init; }

    /// <summary>Counts from 1 for each seller, without gaps, as the law asks.</summary>
    public int Number { get; init; }

    public DateOnly IssuedOn { get; init; }
    public DateOnly DueOn { get; init; }

    /// <summary>The due date, moved by the days that a dispute was open after it.</summary>
    public DateOnly LateAfter { get; set; }

    /// <summary>It doesn't become overdue while a dispute about the order is open.</summary>
    public bool IsDisputed { get; set; }

    public decimal Total { get; init; }

    /// <summary>All payments that weren't undone.</summary>
    public decimal Paid { get; set; }

    /// <summary>All credit notes, with VAT.</summary>
    public decimal Credited { get; set; }

    public InvoiceStatus Status { get; set; }

    /// <summary>What is left to pay. Below zero when the seller has to pay something back.</summary>
    public decimal Balance => Total - Credited - Paid;

    public bool IsOpen => OpenStatuses.Contains(Status);

    /// <summary>When both sides were told that it is overdue.</summary>
    public DateTimeOffset? OverdueAtUtc { get; set; }

    /// <summary>When the seller was asked whether to put the buyer on hold.</summary>
    public DateTimeOffset? HoldSuggestedAtUtc { get; set; }

    /// <summary>The seller's words, such as a bank account. Null when the seller gave none.</summary>
    public string? PaymentInstructions { get; init; }

    /// <summary>The days that the dispute was open after the due date don't count as late.</summary>
    /// <param name="openedOn">The day in Ireland on which the dispute was opened.</param>
    /// <param name="today">Today in Ireland.</param>
    public void EndDispute(DateOnly openedOn, DateOnly today)
    {
        IsDisputed = false;
        DateOnly from = openedOn > LateAfter ? openedOn : LateAfter;
        if (today > from)
            LateAfter = LateAfter.AddDays(today.DayNumber - from.DayNumber);
        Settle(today);
    }

    /// <summary>Sets the status that fits what was paid and credited. An invoice that is void stays void.</summary>
    /// <param name="today">Today in Ireland.</param>
    public void Settle(DateOnly today)
    {
        if (Status == InvoiceStatus.Void)
            return;
        Status = Balance <= 0
            ? Paid == 0 && Credited > 0 ? InvoiceStatus.Void : InvoiceStatus.Paid
            : LateAfter < today && !IsDisputed ? InvoiceStatus.Overdue
            : Paid > 0 ? InvoiceStatus.PartlyPaid
            : InvoiceStatus.Unpaid;
    }
}

/// <summary>
///     The last numbers that a seller used. Lock it before placing an order: that keeps the numbers without gaps,
///     and stops two orders at once from passing a credit limit.
/// </summary>
internal sealed class SellerLedger
{
    public Guid BusinessId { get; init; }
    public int LastInvoice { get; set; }
    public int LastCreditNote { get; set; }
}

/// <summary>What a member filled in at checkout and wants to find there next time. Every role has its own.</summary>
internal sealed class SavedAddress
{
    public Guid MemberId { get; init; }
    public CommerceRole Role { get; init; }
    public required string Name { get; set; }
    public required string Phone { get; set; }
    public string? Line1 { get; set; }
    public string? Line2 { get; set; }
    public string? Town { get; set; }
    public string? County { get; set; }
    public string? Postcode { get; set; }
}
