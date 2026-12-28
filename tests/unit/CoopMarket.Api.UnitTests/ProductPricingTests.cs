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

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10.001)]
    [InlineData(10000000000)]
    public void Should_ReturnUnitPriceError_When_UnitPriceIsOutOfRangeOrOverTwoDecimals(decimal unitPrice)
    {
        PriceInput input = Standard with { UnitPrice = unitPrice };

        string? error = input.Error(CommerceRole.Wholesaler, false);

        Assert.Equal("Enter a positive euro unit price with up to two decimal places.", error);
    }

    [Fact]
    public void Should_AcceptMaxTwoDecimalUnitPrice_When_UnitPriceIsAtUpperBound()
    {
        PriceInput input = Standard with { UnitPrice = 9999999999.99m };

        Assert.Null(input.Error(CommerceRole.Wholesaler, false));
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(100.01)]
    [InlineData(23.123)]
    public void Should_ReturnVatError_When_VatRateIsInvalidForVatRegisteredSeller(decimal vatRate)
    {
        PriceInput input = Standard with { VatRate = vatRate };

        string? error = input.Error(CommerceRole.Wholesaler, false);

        Assert.Equal("Check the VAT percentage.", error);
    }

    [Fact]
    public void Should_ReturnNoVatError_When_UnregisteredSellerSetsPositiveVat()
    {
        PriceInput input = Standard with { VatRate = 13.5m };

        string? error = input.Error(CommerceRole.Retailer, noVat: true);

        Assert.Equal("A business without VAT registration cannot charge VAT.", error);
    }

    [Fact]
    public void Should_AcceptZeroVat_When_SellerIsNotVatRegistered()
    {
        PriceInput input = Standard with { VatRate = 0m };

        Assert.Null(input.Error(CommerceRole.Retailer, noVat: true));
    }

    [Fact]
    public void Should_ReturnSalePriceError_When_SaleDatesProvidedWithoutValidSalePrice()
    {
        PriceInput missingPrice = Standard with { SaleFrom = Start, SaleUntil = Start };
        PriceInput equalToStandard = Standard with { SalePrice = 10m, SaleFrom = Start, SaleUntil = Start };
        PriceInput aboveStandard = Standard with { SalePrice = 12m, SaleFrom = Start, SaleUntil = Start };
        PriceInput threeDecimals = Standard with { SalePrice = 5.555m, SaleFrom = Start, SaleUntil = Start };

        const string expected = "Enter a positive sale price below the standard unit price.";
        Assert.Equal(expected, missingPrice.Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, equalToStandard.Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, aboveStandard.Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, threeDecimals.Error(CommerceRole.Wholesaler, false));
    }

    [Fact]
    public void Should_ReturnSaleDateError_When_SaleWindowIsIncompleteOrInverted()
    {
        PriceInput missingUntil = Standard with { SalePrice = 8m, SaleFrom = Start, SaleUntil = null };
        PriceInput missingFrom = Standard with { SalePrice = 8m, SaleFrom = null, SaleUntil = Start };
        PriceInput inverted = Standard with { SalePrice = 8m, SaleFrom = Start, SaleUntil = Start.AddDays(-1) };

        const string expected = "Choose both sale dates with the end on or after the start.";
        Assert.Equal(expected, missingUntil.Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, missingFrom.Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, inverted.Error(CommerceRole.Wholesaler, false));
    }

    [Fact]
    public void Should_AcceptSingleDaySaleWindow_When_SaleEndEqualsSaleStart()
    {
        PriceInput input = Standard with { SalePrice = 8m, SaleFrom = Start, SaleUntil = Start };

        Assert.Null(input.Error(CommerceRole.Wholesaler, false));
    }

    [Fact]
    public void Should_AcceptNullTiers_When_NonWholesalerSavesPrice()
    {
        PriceInput input = Standard with { Tiers = null };

        Assert.Null(input.Error(CommerceRole.Retailer, false));
    }

    [Fact]
    public void Should_ReturnWholesalerOnlyError_When_RetailerProvidesTiers()
    {
        PriceInput input = Standard with { Tiers = [new(null, 5, 9m)] };

        string? error = input.Error(CommerceRole.Retailer, false);

        Assert.Equal("Only wholesalers can set volume or role prices.", error);
    }

    [Fact]
    public void Should_ReturnTierRowsError_When_TiersExceedLimitOrContainInvalidRow()
    {
        const string expected = "Use up to 100 rows with valid roles, positive quantities and positive euro prices.";
        TierInput[] tooMany = Enumerable.Range(2, 101).Select(q => new TierInput(null, q, 9m)).ToArray();

        Assert.Equal(expected, (Standard with { Tiers = tooMany }).Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, (Standard with { Tiers = [null!] }).Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, (Standard with { Tiers = [new(null, 0, 9m)] }).Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, (Standard with { Tiers = [new(null, 5, 0m)] }).Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, (Standard with { Tiers = [new((CommerceRole)999, 1, 9m)] }).Error(CommerceRole.Wholesaler, false));
    }

    [Fact]
    public void Should_ReturnRoleStartError_When_RoleTierDoesNotStartAtQuantityOne()
    {
        PriceInput input = Standard with { Tiers = [new(CommerceRole.Retailer, 2, 8m)] };

        string? error = input.Error(CommerceRole.Wholesaler, false);

        Assert.Equal("Start each role's prices at quantity 1.", error);
    }

    [Fact]
    public void Should_ReturnDuplicateQuantityError_When_DefaultTierUsesQuantityOneOrRepeatsQuantity()
    {
        const string expected = "Use each quantity once per price list. The standard price already covers quantity 1.";
        PriceInput qtyOneOnDefault = Standard with { Tiers = [new(null, 1, 9m)] };
        PriceInput duplicateOnRole = Standard with { Tiers = [new(CommerceRole.Retailer, 1, 9m), new(CommerceRole.Retailer, 1, 8m)] };

        Assert.Equal(expected, qtyOneOnDefault.Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, duplicateOnRole.Error(CommerceRole.Wholesaler, false));
    }

    [Fact]
    public void Should_ReturnMonotonicPriceError_When_TierPriceIncreasesAboveStandardOrPreviousTier()
    {
        const string expected = "The unit price cannot increase for larger quantities.";
        PriceInput aboveStandard = Standard with { Tiers = [new(null, 5, 11m)] };
        PriceInput increasingRole = Standard with
        {
            Tiers = [new(CommerceRole.Retailer, 1, 8m), new(CommerceRole.Retailer, 10, 9m)]
        };

        Assert.Equal(expected, aboveStandard.Error(CommerceRole.Wholesaler, false));
        Assert.Equal(expected, increasingRole.Error(CommerceRole.Wholesaler, false));
    }

    [Fact]
    public void Should_PreserveValidationOrder_When_MultipleFieldsAreInvalid()
    {
        PriceInput allBroken = new("v", 0m, 200m, 50m, Start, Start.AddDays(-1), [new(null, 1, 99m)]);

        Assert.Equal(
            "Enter a positive euro unit price with up to two decimal places.",
            allBroken.Error(CommerceRole.Retailer, noVat: true));
    }
}
