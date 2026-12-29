using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class CartAndCheckoutRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 29);
    private static readonly VisibleSeller Seller = new(
        Guid.NewGuid(), CommerceRole.Retailer, "Shop", "shop@example.com", true, null,
        "Road", null, "Dublin", null, default, "1234");
    private static readonly ProductOffer Offer = new(
        "Rice", "R", "bag", 3, 10, Guid.NewGuid(), Seller, new BuyerPrice(2, false, "", []), null, false);
    private static readonly CartLine Line = new() { ProductId = Guid.NewGuid(), Name = "Rice", Unit = "bag", Quantity = 5, PriceSeen = 1 };

    [Theory]
    [InlineData(0, null, "SoldOut")]
    [InlineData(2, null, "ShortStock")]
    [InlineData(3, 3, "ShortStock")]
    [InlineData(5, 5, null)]
    public void Repair_respects_stock_and_minimum(int stock, int? expected, string? problem)
    {
        ProductOffer offer = Offer with { Sellable = stock };
        CartLineView view = CartRules.Describe(Line, offer);

        Assert.Equal(expected, CartRules.Fit(offer, Line.Quantity));
        Assert.Equal(problem, view.Problem?.ToString());
        Assert.Equal(stock == 0 ? null : (decimal?)10, view.Total);
        Assert.Equal(1m, view.PriceSeen);
    }

    [Fact]
    public void Raised_minimum_and_withdrawn_product_have_different_repairs()
    {
        ProductOffer offer = Offer with { MinimumOrderQuantity = 6 };

        Assert.Equal(CartProblem.BelowMinimum, CartRules.Describe(Line, offer).Problem);
        Assert.Equal(6, CartRules.Fit(offer, Line.Quantity));
        Assert.Equal(CartProblem.Withdrawn, CartRules.Describe(Line, null).Problem);
        Assert.Null(CartRules.Fit(null, Line.Quantity));
    }

    [Theory]
    [InlineData(null, false, "CountyNeeded")]
    [InlineData("Cork", false, "NoDelivery")]
    [InlineData(null, true, null)]
    [InlineData("Dublin", false, null)]
    public void Collection_waives_delivery_and_county_requirement(string? county, bool collect, string? problem)
    {
        SellerReview review = Review(new ReviewInput(county, collect ? [Seller.Id] : null));

        Assert.Equal(problem, review.Problem?.ToString());
        if (problem is null)
        {
            Assert.Equal(collect ? 10m : 13m, review.Totals!.Total);
            Assert.Equal(Today.AddDays(7), review.DueOn);
        }
    }

    [Fact]
    public void Credit_includes_delivery_and_existing_debt_and_allows_exact_limit()
    {
        var input = new ReviewInput("Dublin", null);
        Assert.Null(Review(input, owed: 7).Problem);
        SellerReview blocked = Review(input, owed: 7.01m);
        Assert.Equal(CheckoutProblem.OverCreditLimit, blocked.Problem);
        Assert.Equal(12.99m, blocked.CreditLeft);
        Assert.Equal(0m, Review(input, owed: 30).CreditLeft);
    }

    [Fact]
    public void Only_private_customers_need_a_seller_phone()
    {
        VisibleSeller seller = Seller with { Phone = null };
        Assert.False(CartRules.CanBuyFrom(CommerceRole.Customer, seller));
        Assert.True(CartRules.CanBuyFrom(CommerceRole.Retailer, seller));
        Assert.Equal(CheckoutProblem.NotForPrivateCustomers, Review(new ReviewInput(null, null), seller: seller).Problem);
    }

    private static SellerReview Review(ReviewInput input, decimal owed = 0, VisibleSeller? seller = null)
    {
        var pricing = new CheckoutPricing(CommerceRole.Customer, input, new Dictionary<Guid, ProductOffer> { [Line.ProductId] = Offer }, Today);
        var cart = new CartSellerView(Seller.Id, Seller.Name, Seller.Role, Seller.ContactEmail,
            PaymentTerm.Net7, false, [CartRules.Describe(Line, Offer)], 10);
        var delivery = new DeliveryOffer(true, new Dictionary<string, decimal> { ["Dublin"] = 3 });
        return pricing.Review(cart, seller ?? Seller, delivery, new TradeTerms(PaymentTerm.Net7, 20, BuyerStatus.Active), owed);
    }
}
