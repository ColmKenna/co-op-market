using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.Modules.Ordering;

internal static class CartRules
{
    public static bool CanBuyFrom(CommerceRole role, VisibleSeller seller) =>
        role != CommerceRole.Customer || seller.Phone is not null;

    /// <returns>How many of these can be bought now, or null for none.</returns>
    public static int? Fit(ProductOffer? offer, int quantity) =>
        offer is null || offer.Sellable < offer.MinimumOrderQuantity
            ? null
            : Math.Clamp(quantity, offer.MinimumOrderQuantity, offer.Sellable);

    public static CartLineView Describe(CartLine line, ProductOffer? offer)
    {
        if (offer is null)
            return new CartLineView(
                line.ProductId, line.Name, line.Unit, null, line.Quantity, null, null, null, null, null, CartProblem.Withdrawn, null);

        CartProblem? problem = offer.Sellable == 0 ? CartProblem.SoldOut
            : line.Quantity > offer.Sellable ? CartProblem.ShortStock
            : line.Quantity < offer.MinimumOrderQuantity ? CartProblem.BelowMinimum
            : null;
        decimal price = offer.Price.UnitPrice;
        return new CartLineView(
            line.ProductId, offer.Name, offer.Unit, offer.ImageId, line.Quantity, offer.MinimumOrderQuantity,
            price, offer.Price.VatLabel, line.PriceSeen == price ? null : line.PriceSeen,
            problem == CartProblem.SoldOut ? null : price * line.Quantity, problem,
            problem == CartProblem.ShortStock ? offer.Sellable : null, offer.IsFinalSale);
    }
}
