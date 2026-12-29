using CoopMarket.Api.Modules.Exchanges.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class PayoutAccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(PayoutStatus.Unfinished, PayoutStatus.Checking, false)]
    [InlineData(PayoutStatus.Unfinished, PayoutStatus.Ready, false)]
    [InlineData(PayoutStatus.Unfinished, PayoutStatus.Unfinished, false)]
    [InlineData(PayoutStatus.Checking, PayoutStatus.Ready, false)]
    [InlineData(PayoutStatus.Checking, PayoutStatus.Unfinished, true)]
    [InlineData(PayoutStatus.Checking, PayoutStatus.Refused, true)]
    [InlineData(PayoutStatus.Ready, PayoutStatus.Checking, false)]
    [InlineData(PayoutStatus.Ready, PayoutStatus.Unfinished, true)]
    [InlineData(PayoutStatus.Ready, PayoutStatus.Refused, true)]
    public void Should_BeNews_When_StripeNeedsTheMemberAgain(PayoutStatus before, PayoutStatus after, bool isNews)
    {
        PayoutAccount account = Create(before);

        Assert.Equal(isNews, account.Update(after, latest: null, Now));
        Assert.Equal(after, account.Status);
        Assert.False(account.Update(after, latest: null, Now));
    }

    [Fact]
    public void Should_BeNewsOnce_When_TheBankReturnsAPayment()
    {
        PayoutAccount account = Create(PayoutStatus.Ready);

        Assert.True(account.Update(PayoutStatus.Unfinished, new BankPayout("po_1", HasFailed: true), Now));
        Assert.False(account.Update(PayoutStatus.Ready, new BankPayout("po_1", HasFailed: true), Now.AddHours(1)));
        Assert.False(account.Update(PayoutStatus.Unfinished, latest: null, Now.AddHours(2)));
        Assert.Equal(Now, account.FailedAtUtc);

        Assert.True(account.Update(PayoutStatus.Ready, new BankPayout("po_2", HasFailed: true), Now.AddHours(3)));
        Assert.False(account.Update(PayoutStatus.Ready, new BankPayout("po_3", HasFailed: false), Now.AddHours(4)));
        Assert.Null(account.FailedAtUtc);
    }

    [Fact]
    public void Should_BeWatched_ForAMonthAfterItWasUsed()
    {
        PayoutAccount account = Create(PayoutStatus.Unfinished);
        account.Watch(Now);
        Assert.Equal(Now.AddHours(1), account.NextCheckAtUtc);

        account.Status = PayoutStatus.Ready;
        account.ScheduleCheck(Now.AddDays(29));
        Assert.Equal(Now.AddDays(29).AddHours(6), account.NextCheckAtUtc);
        account.ScheduleCheck(Now.AddDays(30));
        Assert.Null(account.NextCheckAtUtc);
    }

    private static PayoutAccount Create(PayoutStatus status) =>
        new() { MemberId = Guid.NewGuid(), AccountId = "acct_1", CreatedAtUtc = Now, Status = status };
}
