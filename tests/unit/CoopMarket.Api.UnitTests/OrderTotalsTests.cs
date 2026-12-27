using CoopMarket.Api.Modules.Ordering;

namespace CoopMarket.Api.UnitTests;

public sealed class OrderTotalsTests
{
    [Fact]
    public void Should_AddVatForEachRate_And_DivideTheDeliveryFee()
    {
        // €10 delivery: €7.50 goes with the €30 at 23%, and €2.50 with the €10 at 13.5%.
        OrderTotals totals = OrderTotals.Of([(30m, 23m), (10m, 13.5m)], pricesIncludeVat: false, deliveryFee: 10m);
        Assert.Equal(40m, totals.Goods);
        Assert.Equal(new VatShare(13.5m, 12.20m, 1.65m), totals.Vats[0]);
        Assert.Equal(new VatShare(23m, 36.10m, 8.30m), totals.Vats[1]);
        Assert.Equal(48.30m, totals.Net);
        Assert.Equal(9.95m, totals.Vat);
        Assert.Equal(58.25m, totals.Total);
    }

    [Fact]
    public void Should_ChargePrivateCustomersExactlyWhatTheySaw()
    {
        OrderTotals totals = OrderTotals.Of([(12.30m, 23m), (5m, 0m)], pricesIncludeVat: true, deliveryFee: 4.99m);
        Assert.Equal(17.30m, totals.Goods);
        Assert.Equal(22.29m, totals.Total);
        Assert.Equal(totals.Total, totals.Net + totals.Vat);
        Assert.Equal(0m, totals.Vats[0].Amount);
        // €12.30 holds €2.30, and €3.55 of the delivery holds €0.66.
        Assert.Equal(2.96m, totals.Vats[1].Amount);
    }

    [Fact]
    public void Should_ChargeNoVat_When_TheSellerIsNotRegistered()
    {
        OrderTotals totals = OrderTotals.Of([(30m, null), (0.05m, null)], pricesIncludeVat: false, deliveryFee: 5m);
        Assert.Empty(totals.Vats);
        Assert.Equal(0m, totals.Vat);
        Assert.Equal(35.05m, totals.Total);
        Assert.Equal(35.05m, totals.Net);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Should_AlwaysAddUp(bool pricesIncludeVat)
    {
        var random = new Random(63);
        decimal[] rates = [0m, 4.8m, 9m, 13.5m, 20m, 23m];
        for (int run = 0; run < 500; run++)
        {
            (decimal Total, decimal? VatRate)[] lines =
            [
                .. Enumerable.Range(0, random.Next(1, 12))
                    .Select(_ => (random.Next(1, 100_000) / 100m, (decimal?)rates[random.Next(rates.Length)]))
            ];
            decimal fee = random.Next(0, 5_000) / 100m;
            OrderTotals totals = OrderTotals.Of(lines, pricesIncludeVat, fee);
            Assert.Equal(totals.Total, totals.Net + totals.Vat);
            Assert.Equal(totals.Net, totals.Vats.Sum(vat => vat.Net));
            Assert.Equal(totals.Vat, totals.Vats.Sum(vat => vat.Amount));
            Assert.All(totals.Vats, vat => Assert.True(vat is { Net: >= 0, Amount: >= 0 }));
            if (pricesIncludeVat)
                Assert.Equal(lines.Sum(line => line.Total) + fee, totals.Total);
        }
    }
}
