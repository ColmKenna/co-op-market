using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Places;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class LoanTimeTests
{
    [Theory]
    [InlineData("2026-07-10", "2026-07-10T22:59:59Z", false)] // Ireland is an hour ahead in summer
    [InlineData("2026-07-10", "2026-07-10T23:00:00Z", true)]
    [InlineData("2026-12-10", "2026-12-10T23:59:59Z", false)]
    [InlineData("2026-12-10", "2026-12-11T00:00:00Z", true)]
    public void Should_BeOverdue_When_MidnightInIrelandHasPassed(string dueOn, string now, bool expected)
    {
        var exchange = new Exchange { Id = Guid.NewGuid() };
        exchange.HandOver(DateOnly.Parse(dueOn), DateOnly.Parse(dueOn));

        Assert.Equal(expected, exchange.IsOverdue(Ireland.Today(new FakeTimeProvider(DateTimeOffset.Parse(now)))));
    }

    [Theory]
    [InlineData("2026-07-01", null)]
    [InlineData("2026-07-02", "2026-07-02")]
    [InlineData("2026-07-04", "2026-07-04")]
    [InlineData("2026-07-05", "2026-07-03")]
    [InlineData("2026-08-01", "2026-07-30")]
    public void Should_RemindBeforeTheEnd_When_TheLoanIsLongEnough(string dueOn, string? expected) =>
        Assert.Equal(
            expected is null ? null : DateOnly.Parse(expected),
            Exchange.ReminderFor(new DateOnly(2026, 7, 1), DateOnly.Parse(dueOn)));
}
