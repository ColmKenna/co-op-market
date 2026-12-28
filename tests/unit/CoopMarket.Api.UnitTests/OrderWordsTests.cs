using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Web.Pages.Orders;
using CoopMarket.Web.Services;
using OrderTask = CoopMarket.Web.Services.OrderTask;
using ApiOrder = CoopMarket.Api.Modules.Ordering.Data.Order;
using ApiStatus = CoopMarket.Api.Modules.Ordering.Data.OrderStatus;
using Party = CoopMarket.Api.Modules.Ordering.Data.Party;

namespace CoopMarket.Api.UnitTests;

public sealed class OrderWordsTests
{
    [Theory]
    [InlineData("2026-07-20", "due today")]
    [InlineData("2026-07-21", "due tomorrow")]
    [InlineData("2026-07-25", "due in 5 days")]
    [InlineData("2026-07-19", "1 day late")]
    [InlineData("2026-07-10", "10 days late")]
    public void Should_SayHowLongIsLeftToPay(string dueOn, string expected)
    {
        var order = new OrderSummaryDto(
            Guid.NewGuid(), 1, true, "Farm", 1, default, OrderStatus.Placed, InvoiceStatus.Unpaid, DateOnly.Parse(dueOn));
        Assert.Equal(expected, OrderWords.DescribeDue(order, new DateOnly(2026, 7, 20)));
        Assert.Null(OrderWords.DescribeDue(order with { InvoiceStatus = InvoiceStatus.Void }, new DateOnly(2026, 7, 20)));
        Assert.Contains("paused", OrderWords.DescribeDue(order with { IsDisputed = true }, new DateOnly(2026, 7, 20)));
    }

    [Theory]
    [InlineData(112, 100, "12% more than by this day last month.")]
    [InlineData(50, 100, "50% less than by this day last month.")]
    [InlineData(0, 100, "100% less than by this day last month.")]
    [InlineData(100.4, 100, "About the same as by this day last month.")]
    [InlineData(5, 0, "You had no sales by this day last month.")]
    [InlineData(0, 0, "No sales yet this month.")]
    public void Should_CompareRevenueWithLastMonth(double revenue, double before, string expected) =>
        Assert.Equal(expected, OrderWords.DescribeChange((decimal)revenue, (decimal)before));

    [Fact]
    public void Should_HaveWordsForEveryProductChange()
    {
        Assert.All(
            Enum.GetValues<ProductChangeKind>(),
            kind => Assert.NotEmpty(CoopMarket.Web.Pages.Products.IndexModel.Describe(kind)));
        Assert.Equal(
            Enum.GetNames<CoopMarket.Api.Modules.Catalogue.Data.ProductChangeKind>(), Enum.GetNames<ProductChangeKind>());
    }

    [Fact]
    public void Should_HaveWordsForEveryStatus()
    {
        var order = new OrderSummaryDto(Guid.NewGuid(), 1, true, "Farm", 1, default, OrderStatus.Placed, InvoiceStatus.Unpaid, default);
        Assert.All(Enum.GetValues<OrderTask>(), task => Assert.Contains("Farm", OrderWords.Describe(new PendingOrderDto(task, order))));
        Assert.Equal(Enum.GetNames<CoopMarket.Api.Modules.Ordering.OrderTask>(), Enum.GetNames<OrderTask>());
        Assert.All(Enum.GetValues<OrderStatus>(), status => Assert.NotEmpty(OrderWords.Describe(status, collects: true)));
        Assert.All(Enum.GetValues<InvoiceStatus>(), status => Assert.NotEmpty(OrderWords.Describe(status)));
        Assert.Equal(Enum.GetNames<ApiStatus>(), Enum.GetNames<OrderStatus>());
        Assert.All(Enum.GetValues<PaymentMethod>(), method => Assert.NotEmpty(OrderWords.Describe(method)));
        Assert.Equal(Enum.GetNames<CoopMarket.Api.Modules.Ordering.Data.PaymentMethod>(), Enum.GetNames<PaymentMethod>());
        Assert.Equal(Enum.GetNames<CoopMarket.Api.Modules.Ordering.Data.InvoiceStatus>(), Enum.GetNames<InvoiceStatus>());
    }

    [Fact]
    public void Should_FitInAnAlert_When_NamesAreLong()
    {
        var order = new ApiOrder
        {
            Number = 10001, Status = ApiStatus.Dispatched, ExpectedOn = new DateOnly(2026, 9, 30),
            Seller = new Party { Name = new string('S', 120) }, Buyer = new Party { Name = "Bob" },
            DeliverTo = new CoopMarket.Api.Modules.Ordering.Data.DeliveryAddress
            {
                Name = "Bob", Phone = "1", Line1 = "1", Town = "Cork", County = "Cork"
            },
            Courier = new string('C', 60), Tracking = new string('T', 60)
        };
        string text = Fulfilment.Describe(order);
        Assert.Equal(200, text.Length);
        Assert.Contains("expected on 30 September 2026", text);
    }
}
