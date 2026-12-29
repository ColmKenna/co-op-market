using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What the Moderation module may see of refunds, and do about them.</summary>
internal interface IRefundDesk
{
    /// <returns>One page of the refunds that failed and that nobody dealt with, oldest first. Each has its exchange and request.</returns>
    /// <param name="exceptMemberId">Whose own refunds to leave out, or null.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    Task<(IReadOnlyList<SharingRefund> Refunds, bool HasMore)> FindFailedAsync(
        Guid? exceptMemberId, int page, CancellationToken cancellationToken);

    /// <returns>The request that led to a refund, or null.</returns>
    Task<ListingRequest?> FindRequestAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Asks Stripe again.</summary>
    /// <returns>Whether that starts now. It doesn't unless the refund failed.</returns>
    Task<bool> RetryAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Records that a moderator dealt with a failed refund outside Stripe.</summary>
    /// <returns>Whether it is recorded. It isn't unless the refund failed.</returns>
    Task<bool> SettleAsync(Guid id, string accountId, CancellationToken cancellationToken);
}

/// <summary>Carries out at Stripe what <see cref="Exchange.Refund" /> started.</summary>
internal sealed class SharingRefunds(
    ExchangesDbContext db, ExchangeWriter writer, IRefundProvider provider, TimeProvider clock, ILogger<SharingRefunds> logger)
    : IRefundDesk
{
    private const int BatchSize = 25;
    private const int PageSize = 20;

    /// <summary>How long to wait when we never heard back. By then, nothing from the last try is still on its way.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    /// <summary>Asks Stripe for each refund that is due, or what became of it.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        if (!provider.IsConfigured)
            return;

        DateTimeOffset now = clock.GetUtcNow();
        // While a transfer to the sharer is under way, we don't know yet whether they have to give their part back.
        List<Guid> due = await db.Refunds
            .Where(refund => refund.NextStepAtUtc <= now &&
                             (refund.StripeId != null || refund.Exchange.Payment!.NextTransferAtUtc == null))
            .OrderBy(refund => refund.NextStepAtUtc).ThenBy(refund => refund.Id)
            .Select(refund => refund.Id).Take(BatchSize).ToListAsync(cancellationToken);
        foreach (Guid id in due)
            await GoOnAsync(id, cancellationToken);
    }

    private async Task GoOnAsync(Guid id, CancellationToken cancellationToken)
    {
        SharingRefund? due = null;
        DateTimeOffset now = clock.GetUtcNow();
        // Saved first, so that nobody else asks Stripe at the same time.
        bool isOurs = await ChangeAsync(
            id,
            refund =>
            {
                if (!(refund.NextStepAtUtc <= now))
                    return false;

                refund.NextStepAtUtc = now + RetryAfter;
                due = refund;
                return true;
            },
            cancellationToken);
        if (!isOurs)
            return;

        // Stripe repeats its answer to a key, also when it was no. The next try needs another one.
        RefundResult result = await AskStripeAsync(due!, $"{id:N}-{now.ToUnixTimeSeconds()}", cancellationToken);
        if (result.Outcome == RefundOutcome.Unknown)
            return;
        if (result.Outcome is RefundOutcome.Failed or RefundOutcome.ShareGone)
            logger.LogError("The refund {RefundId} failed ({Outcome}), so a moderator has to step in", id, result.Outcome);

        await ChangeAsync(
            id,
            refund =>
            {
                if (refund.Record(result, clock.GetUtcNow()))
                {
                    writer.Alert(refund.Exchange, refund.Exchange.Request.SeekerId, AlertKind.RefundStarted);
                    writer.Alert(refund.Exchange, refund.Exchange.Request.SharerId, AlertKind.RefundStarted);
                }

                return true;
            },
            cancellationToken);
    }

    private async Task<RefundResult> AskStripeAsync(SharingRefund refund, string key, CancellationToken cancellationToken)
    {
        if (refund.StripeId is { } stripeId)
            return await provider.ReadAsync(stripeId, refund.Cents, cancellationToken);

        SharingPayment payment = refund.Exchange.Payment!;
        if (payment is { TransferId: { } transferId, OverpaidCents: > 0 and var cents })
            switch (await provider.TakeBackAsync(transferId, cents, key, cancellationToken))
            {
                case null:
                    return new(RefundOutcome.Unknown);
                case false:
                    return new(RefundOutcome.ShareGone);
            }

        return await provider.RefundAsync(refund.Id, refund.Cents, payment.SessionId!, key, cancellationToken);
    }

    public async Task<(IReadOnlyList<SharingRefund> Refunds, bool HasMore)> FindFailedAsync(
        Guid? exceptMemberId, int page, CancellationToken cancellationToken)
    {
        IQueryable<SharingRefund> failed = db.Refunds.AsNoTracking().Include(refund => refund.Exchange.Request)
            .Where(refund => refund.FailedAtUtc != null && refund.SettledAtUtc == null);
        if (exceptMemberId is { } member)
            failed = failed.Where(refund => refund.Exchange.Request.SharerId != member && refund.Exchange.Request.SeekerId != member);
        List<SharingRefund> found = await failed.OrderBy(refund => refund.FailedAtUtc).ThenBy(refund => refund.Id)
            .Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync(cancellationToken);
        return ([.. found.Take(PageSize)], found.Count > PageSize);
    }

    public Task<ListingRequest?> FindRequestAsync(Guid id, CancellationToken cancellationToken) =>
        db.Refunds.Where(refund => refund.Id == id).Select(refund => refund.Exchange.Request).AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);

    public Task<bool> RetryAsync(Guid id, CancellationToken cancellationToken) =>
        ChangeAsync(id, refund => refund.Retry(clock.GetUtcNow()), cancellationToken);

    public Task<bool> SettleAsync(Guid id, string accountId, CancellationToken cancellationToken) =>
        ChangeAsync(id, refund => refund.Settle(accountId, clock.GetUtcNow()), cancellationToken);

    private Task<bool> ChangeAsync(Guid id, Func<SharingRefund, bool> change, CancellationToken cancellationToken) =>
        writer.TrySaveAndDeliverAsync(
            async () => await db.Refunds.Include(refund => refund.Exchange.Request)
                .SingleOrDefaultAsync(refund => refund.Id == id, cancellationToken) is { } refund && change(refund),
            cancellationToken);
}
