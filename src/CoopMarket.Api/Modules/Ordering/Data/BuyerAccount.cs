using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Ordering.Data;

/// <summary>When an invoice is due. Stored as the number of days, so never change a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PaymentTerm>))]
internal enum PaymentTerm
{
    DueOnReceipt = 0,
    Net7 = 7,
    Net14 = 14,
    Net30 = 30,
    Net60 = 60
}

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BuyerStatus>))]
internal enum BuyerStatus
{
    Active = 0,

    /// <summary>Can't place new orders, and is told to contact the seller.</summary>
    OnHold = 1,

    /// <summary>Doesn't see the seller's products, and isn't told why.</summary>
    Blocked = 2
}

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LimitChoice>))]
internal enum LimitChoice
{
    /// <summary>What the seller set for everyone.</summary>
    Standard = 0,
    Unlimited = 1,
    Own = 2
}

/// <summary>What a seller set for all buyers. Without a row, the defaults of this class apply.</summary>
internal sealed class CreditSettings
{
    public Guid BusinessId { get; init; }
    public PaymentTerm BusinessTerm { get; set; } = PaymentTerm.Net30;

    /// <summary>For private customers, who are strangers more often than not.</summary>
    public PaymentTerm PrivateTerm { get; set; } = PaymentTerm.DueOnReceipt;

    /// <summary>How much a buyer may owe at once. Null for no limit.</summary>
    public decimal? CreditLimit { get; set; }

    /// <summary>How buyers pay, such as a bank account. New invoices get a copy.</summary>
    public string? PaymentInstructions { get; set; }
}

/// <summary>A buyer who trades with a seller, and what the seller set for this buyer only.</summary>
internal sealed class BuyerAccount
{
    public Guid BusinessId { get; init; }
    public Guid BuyerId { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>Null for what the seller set for everyone.</summary>
    public PaymentTerm? Term { get; set; }

    public LimitChoice LimitChoice { get; set; }

    /// <summary>Only set with <see cref="LimitChoice.Own" />.</summary>
    public decimal? CreditLimit { get; set; }

    public BuyerStatus Status { get; set; }

    /// <summary>Set while an invoice was 30 days late, until nothing is overdue any more.</summary>
    public DateTimeOffset? AtRiskSinceUtc { get; init; }
}
