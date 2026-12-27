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

/// <param name="Name">Null when the seller isn't trading any more.</param>
public sealed record CartSellerDto(
    Guid BusinessId, string? Name, CommerceRole? Role, CartLineDto[] Lines, decimal Subtotal);

public sealed record CartDto(CartSellerDto[] Sellers, decimal Total);

public sealed record CartCountDto(int Count);
