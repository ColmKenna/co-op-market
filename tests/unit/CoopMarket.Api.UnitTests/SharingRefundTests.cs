using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class SharingRefundTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Should_WatchARefundForAMonth_BecauseABankCanSendItBack()
    {
        SharingRefund refund = Create();
        Assert.True(refund.Record(new RefundResult(RefundOutcome.Pending, "re_1"), Now));
        Assert.Equal((RefundStatus.Started, Now.AddHours(1)), (refund.Status, refund.NextStepAtUtc));

        Assert.False(refund.Record(new RefundResult(RefundOutcome.Succeeded, "re_1"), Now.AddHours(1)));
        Assert.Equal((RefundStatus.Refunded, Now.AddHours(25)), (refund.Status, refund.NextStepAtUtc));
        Assert.False(refund.Record(new RefundResult(RefundOutcome.Succeeded, "re_1"), Now.AddDays(31)));
        Assert.Equal((Now.AddHours(1), null), (refund.RefundedAtUtc, refund.NextStepAtUtc));
    }

    [Theory]
    [InlineData("Failed", false)]
    [InlineData("ShareGone", true)]
    public void Should_WaitForAModerator_When_ItFails(string outcome, bool isShareGone)
    {
        SharingRefund refund = Create();
        Assert.False(refund.Retry(Now));
        Assert.False(refund.Settle("mod", Now));
        refund.Record(new RefundResult(RefundOutcome.Succeeded, "re_1"), Now);
        refund.Record(new RefundResult(Enum.Parse<RefundOutcome>(outcome)), Now.AddDays(1));
        Assert.Equal((RefundStatus.Failed, null, null, isShareGone), (refund.Status, refund.RefundedAtUtc, refund.NextStepAtUtc, refund.IsShareGone));

        Assert.True(refund.Retry(Now.AddDays(2)));
        Assert.Equal((RefundStatus.Started, null, Now.AddDays(2)), (refund.Status, refund.StripeId, refund.NextStepAtUtc));
        Assert.True(refund.Record(new RefundResult(RefundOutcome.Succeeded, "re_2"), Now.AddDays(2)));
        refund.Record(new RefundResult(RefundOutcome.Failed, "re_2"), Now.AddDays(3));

        Assert.True(refund.Settle("mod", Now.AddDays(4)));
        Assert.Equal((RefundStatus.Settled, "mod"), (refund.Status, refund.SettledBy));
        Assert.False(refund.Retry(Now.AddDays(4)));
    }

    [Fact]
    public void Should_RefundWhatIsLeft_And_NeverMoreThanWasPaid()
    {
        Exchange exchange = CreateExchange();
        Assert.False(exchange.Refund(Guid.NewGuid(), 100, Now));

        exchange.Payment!.Complete(Now);
        Assert.False(exchange.Refund(Guid.NewGuid(), 1251, Now));
        Assert.True(exchange.Refund(Guid.NewGuid(), 500, Now));
        Assert.Equal((750, 750, 0), (exchange.Payment.ShareCents, exchange.Payment.RefundableCents, exchange.Payment.OverpaidCents));

        exchange.Payment.TransferCents = 750;
        exchange.Payment.PassOn("tr_1", Now);
        Assert.True(exchange.Refund(Guid.NewGuid(), 200, Now));
        Assert.Equal((550, 200), (exchange.Payment.ShareCents, exchange.Payment.OverpaidCents));

        exchange.Close(memberId: null, reason: null, Now);
        Assert.Equal([(500, false), (200, false), (550, true)], exchange.Refunds.Select(refund => (refund.Cents, refund.Id == exchange.Id)));
        Assert.Equal((0, 0), (exchange.Payment.ShareCents, exchange.Payment.RefundableCents));
    }

    [Theory]
    [InlineData(1250, 62, 500, 37)]
    [InlineData(1250, 0, 500, 0)]
    [InlineData(99999999, 49999999, 33333333, 33333332)]
    [InlineData(50, 1, 1, 0)]
    public void Should_KeepLessCommission_InProportion_To_WhatIsRefunded(int gross, int commission, int refund, int kept)
    {
        Exchange exchange = CreateExchange(gross, commission);
        SharingPayment payment = exchange.Payment!;
        payment.Complete(Now);
        Assert.Equal((commission, gross - commission), (payment.KeptCents, payment.ShareCents));
        payment.TransferCents = payment.ShareCents;
        payment.PassOn("tr_1", Now);

        Assert.True(exchange.Refund(Guid.NewGuid(), refund, Now));
        Assert.Equal((kept, gross - refund - kept), (payment.KeptCents, payment.ShareCents));
        Assert.Equal(gross - commission - payment.ShareCents, payment.OverpaidCents);

        exchange.Close(memberId: null, reason: null, Now);
        Assert.Equal((0, 0, gross - commission), (payment.KeptCents, payment.ShareCents, payment.OverpaidCents));
    }

    [Fact]
    public void Should_NeverPayTheSharerMore_After_AnotherRefund()
    {
        Exchange exchange = CreateExchange(gross: 199, commission: 99);
        SharingPayment payment = exchange.Payment!;
        payment.Complete(Now);
        for (int? before = payment.ShareCents; payment.RefundableCents > 0; before = payment.ShareCents)
        {
            Assert.True(exchange.Refund(Guid.NewGuid(), 1, Now));
            Assert.InRange(payment.ShareCents!.Value, 0, before!.Value);
            Assert.Equal(payment.RefundableCents, payment.ShareCents + payment.KeptCents);
        }

        Assert.Equal(0, payment.KeptCents);
    }

    [Fact]
    public void Should_CountPaymentsFromBeforeTheCommission_AsFree()
    {
        SharingPayment payment = new() { GrossCents = 1250 };
        payment.Complete(Now);
        Assert.Equal((0, 1250), (payment.PlatformShareCents, payment.NetCents));
    }

    [Fact]
    public void Should_RefundNothing_When_NothingWasPaid()
    {
        Exchange exchange = CreateExchange();
        exchange.Close(memberId: null, reason: null, Now);
        Assert.Empty(exchange.Refunds);
    }

    private static Exchange CreateExchange(int gross = 1250, int commission = 0) => new()
    {
        Id = Guid.NewGuid(), Status = ExchangeStatus.Agreed,
        Payment = new SharingPayment { GrossCents = gross, PlatformShareCents = commission }
    };

    private static SharingRefund Create() =>
        new() { Id = Guid.NewGuid(), ExchangeId = Guid.NewGuid(), Cents = 1250, AskedAtUtc = Now, NextStepAtUtc = Now };
}
