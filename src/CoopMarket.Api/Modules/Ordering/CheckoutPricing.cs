using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.Modules.Ordering;

internal sealed class CheckoutPricing(
    CommerceRole role, ReviewInput input, IReadOnlyDictionary<Guid, ProductOffer> offers, DateOnly today)
{
    public SellerReview Review(
        CartSellerView cart, VisibleSeller? seller, DeliveryOffer delivery, TradeTerms? terms,
        decimal owed)
    {
        bool collects = delivery.Collection && input.CollectFrom?.Contains(cart.BusinessId) == true;
        string[] counties = [.. delivery.Fees.Keys.Order(StringComparer.Ordinal)];
        decimal? fee = collects ? 0
            : input.County is { } county && delivery.Fees.TryGetValue(county, out decimal amount) ? amount
            : null;
        if (seller is null || terms is null || cart.Lines.Any(line => line.Problem is not null))
            return Answer(CheckoutProblem.Lines);
        if (terms.Status == BuyerStatus.OnHold)
            return Answer(CheckoutProblem.OnHold);
        if (!CartRules.CanBuyFrom(role, seller))
            return Answer(CheckoutProblem.NotForPrivateCustomers);
        if (fee is not { } delivers)
            return Answer(input.County is null && counties.Length > 0 ? CheckoutProblem.CountyNeeded : CheckoutProblem.NoDelivery);

        OrderTotals totals = OrderTotals.Of(
            cart.Lines.Select(line => (line.Total!.Value, offers[line.ProductId].VatRate)), role == CommerceRole.Customer, delivers);
        DateOnly due = today.AddDays((int)terms.Term);
        return terms.CreditLimit is { } limit && owed + totals.Total > limit
            ? Answer(CheckoutProblem.OverCreditLimit, totals, due, Math.Max(0, limit - owed))
            : Answer(null, totals, due);

        SellerReview Answer(CheckoutProblem? problem, OrderTotals? totals = null, DateOnly? due = null, decimal? creditLeft = null) =>
            new(cart, seller?.Phone, delivery.Collection, collects, counties, totals, due, problem, creditLeft);
    }
}
