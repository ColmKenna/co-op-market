using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <summary>What stands in the way of buying a line in the cart. Withdrawn and sold-out lines aren't counted.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CartProblem>))]
public enum CartProblem
{
    Withdrawn,
    SoldOut,
    ShortStock,
    BelowMinimum
}

/// <param name="PriceSeen">The price that the buyer last saw, if it is different now.</param>
/// <param name="Left">How many are left, if that is fewer than the buyer wants.</param>
public sealed record CartLineDto(
    Guid ProductId, string Name, string Unit, Guid? ImageId, int Quantity, int? MinimumOrderQuantity,
    decimal? UnitPrice, string? VatLabel, decimal? PriceSeen, decimal? Total, CartProblem? Problem, int? Left);

/// <param name="Name">Null when the seller doesn't trade any more, or not with this buyer.</param>
/// <param name="IsOnHold">Whether the seller stopped this buyer from placing new orders.</param>
public sealed record CartSellerDto(
    Guid BusinessId, string? Name, CommerceRole? Role, string? ContactEmail, PaymentTerm? Term, bool IsOnHold, CartLineDto[] Lines, decimal Subtotal);

public sealed record CartDto(CartSellerDto[] Sellers, decimal Total);

public sealed record CartCountDto(int Count);

/// <summary>When an invoice is due.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PaymentTerm>))]
public enum PaymentTerm
{
    DueOnReceipt,
    Net7,
    Net14,
    Net30,
    Net60
}

/// <summary>Whether a buyer can order from a seller. A blocked buyer doesn't see the seller's products either.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BuyerStatus>))]
public enum BuyerStatus
{
    Active,
    OnHold,
    Blocked
}

[JsonConverter(typeof(JsonStringEnumConverter<LimitChoice>))]
public enum LimitChoice
{
    Standard,
    Unlimited,
    Own
}

/// <param name="Name">Null when the buyer left coop-market.</param>
/// <param name="Term">Null for what the seller set for everyone.</param>
public sealed record BuyerDto(
    Guid Id, string? Name, PaymentTerm? Term, LimitChoice LimitChoice, decimal? CreditLimit, BuyerStatus Status);

public sealed record CreditDto(
    PaymentTerm BusinessTerm, PaymentTerm PrivateTerm, decimal? CreditLimit, BuyerDto[] Buyers, bool HasMore);
