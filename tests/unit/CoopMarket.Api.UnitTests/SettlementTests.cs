using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class SettlementTests
{
    [Theory]
    [InlineData(0, 0, "2026-07-31", "Unpaid")]
    [InlineData(0, 0, "2026-08-01", "Overdue")]
    [InlineData(10, 0, "2026-07-31", "PartlyPaid")]
    [InlineData(10, 0, "2026-08-01", "Overdue")]
    [InlineData(0, 10, "2026-07-31", "Unpaid")]
    [InlineData(90, 10, "2026-08-01", "Paid")]
    [InlineData(100, 10, "2026-08-01", "Paid")]
    [InlineData(0, 100, "2026-08-01", "Void")]
    public void Should_FollowFromWhatWasPaidAndCredited(int paid, int credited, string today, string expected)
    {
        var invoice = new Invoice { Total = 100, DueOn = new DateOnly(2026, 7, 31), Paid = paid, Credited = credited };
        invoice.Settle(DateOnly.Parse(today));
        Assert.Equal(expected, invoice.Status.ToString());
    }

    [Fact]
    public void Should_StayVoid()
    {
        var invoice = new Invoice { Total = 100, Paid = 50, Credited = 100, Status = InvoiceStatus.Void };
        invoice.Settle(new DateOnly(2026, 7, 31));
        Assert.Equal(InvoiceStatus.Void, invoice.Status);
    }

    [Fact]
    public void Should_DivideCreditNotesOverTheRates_And_LeaveNothingAtTheEnd()
    {
        var random = new Random(7);
        for (int run = 0; run < 500; run++)
        {
            VatShare[] invoiced =
            [
                .. new[] { 0m, 9m, 13.5m, 23m }.Take(random.Next(1, 5)).Select(rate =>
                {
                    decimal net = random.Next(1, 20_000) / 100m;
                    return new VatShare(rate, net, Math.Round(net * rate / 100, 2, MidpointRounding.AwayFromZero));
                })
            ];
            List<VatShare> credited = [];
            decimal left = invoiced.Sum(vat => vat.Net + vat.Amount);
            while (left > 0)
            {
                decimal amount = random.Next(4) == 0 ? left : Math.Min(left, random.Next(1, 9_000) / 100m);
                VatShare[] shares = CreditShares.Divide(invoiced, credited, amount);
                Assert.Equal(amount, shares.Sum(share => share.Net + share.Amount));
                Assert.All(shares, share => Assert.True(share.Net >= 0 && share.Amount >= 0));
                credited.AddRange(shares);
                left -= amount;
            }

            Assert.All(invoiced, vat =>
            {
                Assert.Equal(vat.Net, credited.Where(share => share.Rate == vat.Rate).Sum(share => share.Net));
                Assert.Equal(vat.Amount, credited.Where(share => share.Rate == vat.Rate).Sum(share => share.Amount));
            });
        }
    }

    [Fact]
    public void Should_HaveNoShares_When_TheSellerIsNotRegisteredForVat() => Assert.Empty(CreditShares.Divide([], [], 5m));
}
