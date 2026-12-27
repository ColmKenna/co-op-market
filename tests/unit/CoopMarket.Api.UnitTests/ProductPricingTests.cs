using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Places;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class ProductPricingTests
{
    private static readonly DateOnly Start = new(2026, 6, 1);
    private static readonly PriceInput Standard = new("v", 10m, 23m, null, null, null, []);
    private static Product Example() => new()
    {
        Name = "Apples", Description = "Green", Sku = "A", Unit = "box",
        SellerRole = CommerceRole.Wholesaler, UnitPrice = 10m, VatRate = 23m,
        SalePrice = 8m, SaleFrom = Start, SaleUntil = Start.AddDays(1),
        Tiers =
        {
            new PriceTier { Quantity = 10, Price = 7m },
            new PriceTier { Role = CommerceRole.Retailer, Quantity = 1, Price = 9m },
            new PriceTier { Role = CommerceRole.Retailer, Quantity = 20, Price = 6m }
        }
    };

    [Fact]
    public void Should_ExposeOnlyApplicablePrices()
    {
        Product p = Example();
        DateOnly today = Start.AddDays(-1);
        var retail = ProductPricing.Quote(p, CommerceRole.Retailer, 20, false, today);
        Assert.Equal(6m, retail.UnitPrice);
        Assert.Equal("Excludes VAT", retail.VatLabel);
        Assert.Equal([9m, 6m], retail.Tiers.Select(t => t.UnitPrice));
        var wholesale = ProductPricing.Quote(p, CommerceRole.Wholesaler, 10, false, today);
        Assert.Equal([10m, 7m], wholesale.Tiers.Select(t => t.UnitPrice));
        var customer = ProductPricing.Quote(p, CommerceRole.Customer, 10, false, today);
        Assert.Equal(8.61m, customer.UnitPrice);
        Assert.Empty(customer.Tiers);
        p.UnitPrice = 1.50m;
        Assert.Equal(1.85m, ProductPricing.Quote(p, CommerceRole.Customer, 1, false, today).UnitPrice);
        p.UnitPrice = 10m;
        Assert.Equal(7m, ProductPricing.Quote(p, CommerceRole.Customer, 10, true, today).UnitPrice);
        Assert.Equal(10m, ProductPricing.Quote(p, CommerceRole.Salesperson, 1, false, today).UnitPrice);
    }

    [Fact]
    public void Should_UseDublinDatesAndNeverRaiseAPriceDuringASale()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 5, 31, 22, 59, 59, TimeSpan.Zero));
        Product p = Example();
        BuyerPrice Quote(int units) => ProductPricing.Quote(p, CommerceRole.Retailer, units, false, Ireland.Today(clock));
        Assert.False(Quote(1).Sale);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Quote(1).Sale);
        Assert.Equal(8m, Quote(1).UnitPrice);
        Assert.Equal(6m, Quote(20).UnitPrice);
        Assert.False(Quote(20).Sale);
        clock.Advance(TimeSpan.FromDays(2) - TimeSpan.FromSeconds(1));
        Assert.True(Quote(1).Sale);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(9m, Quote(1).UnitPrice);
        Assert.False(Quote(1).Sale);
    }

    [Fact]
    public void Should_RejectInvalidPricesAndRoleOverrides()
    {
        string? Error(PriceInput input) => input.Error(CommerceRole.Wholesaler, false);
        Assert.Null(Error(Standard));
        Assert.NotNull(Error(Standard with { UnitPrice = 0 }));
        Assert.NotNull(Error(Standard with { UnitPrice = 9.999m }));
        Assert.NotNull(Error(Standard with { SalePrice = 5 }));
        Assert.NotNull(Error(Standard with { SalePrice = 5, SaleFrom = Start, SaleUntil = Start.AddDays(-1) }));
        Assert.NotNull(Standard.Error(CommerceRole.Retailer, true));
        Assert.NotNull(Error(Standard with { Tiers = [new(null, 10, 7), new(null, 20, 8)] }));
        Assert.NotNull(Error(Standard with { Tiers = [new(null, 10, 7), new(null, 10, 7)] }));
        Assert.NotNull(Error(Standard with { Tiers = [new(CommerceRole.Customer, 2, 5)] }));
        var all = Standard with { Tiers = Enum.GetValues<CommerceRole>().Select(r => new TierInput(r, 1, 8)).ToArray() };
        Assert.Null(Error(all));
        Assert.NotNull(all.Error(CommerceRole.Retailer, false));
    }
}
