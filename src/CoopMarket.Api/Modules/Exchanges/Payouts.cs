using System.Linq.Expressions;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <param name="IsAvailable">Whether members can use payouts at all.</param>
/// <param name="WaitingCents">What others paid the member for things that changed hands, and that we haven't passed on yet.</param>
/// <param name="FailedAtUtc">When the last payment into their bank account failed, or null when it didn't.</param>
internal sealed record PayoutsResponse(bool IsAvailable, PayoutStatus Status, long WaitingCents, DateTimeOffset? FailedAtUtc);

/// <param name="Url">Where the member continues. It works once, and only for a few minutes.</param>
internal sealed record PayoutLinkResponse(string Url);

/// <summary>Gets the money that seekers pay to the sharers.</summary>
internal sealed class Payouts(
    ExchangesDbContext db, ExchangeWriter writer, IPayoutProvider provider, IAccountDetails accounts, TimeProvider clock,
    ILogger<Payouts> logger)
{
    private const int BatchSize = 25;

    /// <summary>How long to wait before trying a transfer again. By then, nothing from the last try is still on its way.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    /// <summary>
    ///     Money that belongs to the sharer and that we still hold, or may have sent. It is theirs once it changed hands. Until
    ///     then the seeker can get it back, and Stripe only returns a transfer while the sharer still has the money there.
    /// </summary>
    public static readonly Expression<Func<Exchange, bool>> IsWaiting = exchange =>
        exchange.Payment!.PaidAtUtc != null && exchange.Payment.TransferId == null &&
        (exchange.Payment.NextTransferAtUtc != null ||
         exchange.Payment.NetCents > (exchange.Payment.RefundCents ?? 0) - (exchange.Payment.PlatformRefundCents ?? 0)) &&
        (exchange.Status == ExchangeStatus.OnLoan || exchange.Status == ExchangeStatus.Completed ||
         exchange.Status == ExchangeStatus.NotReturned);

    public async Task<PayoutsResponse> GetAsync(Guid memberId, CancellationToken cancellationToken)
    {
        PayoutAccount? account = await FindAsync(memberId, cancellationToken);
        long waiting = await db.Exchanges.Where(exchange => exchange.Request.SharerId == memberId).Where(IsWaiting)
            .SumAsync(
                exchange => (long)exchange.Payment!.NetCents! - (exchange.Payment.RefundCents ?? 0) +
                            (exchange.Payment.PlatformRefundCents ?? 0),
                cancellationToken);
        return new(provider.IsConfigured, account?.Status ?? PayoutStatus.NotStarted, waiting, account?.FailedAtUtc);
    }

    public async Task<PayoutStatus> GetStatusAsync(Guid memberId, CancellationToken cancellationToken) =>
        (await FindAsync(memberId, cancellationToken))?.Status ?? PayoutStatus.NotStarted;

    /// <summary>Opens an account for a member who has none, and makes a link to it.</summary>
    /// <returns>Where the member continues, or null when Stripe isn't available.</returns>
    public async Task<string?> StartAsync(Guid memberId, string signInId, CancellationToken cancellationToken)
    {
        if (!provider.IsConfigured ||
            (await FindAsync(memberId, cancellationToken) ?? await CreateAsync(memberId, signInId, cancellationToken)) is not { } account ||
            await provider.CreateLinkAsync(account.AccountId, account.Status == PayoutStatus.Ready, cancellationToken) is not { } url)
            return null;

        await ChangeAsync(memberId, current => current.Watch(clock.GetUtcNow()), cancellationToken);
        return url;
    }

    private async Task<PayoutAccount?> CreateAsync(Guid memberId, string signInId, CancellationToken cancellationToken)
    {
        if ((await accounts.GetAsync(signInId, cancellationToken)).Email is not { } email ||
            await provider.CreateAccountAsync(memberId, email, cancellationToken) is not { } accountId)
            return null;

        PayoutAccount account = new() { MemberId = memberId, AccountId = accountId, CreatedAtUtc = clock.GetUtcNow() };
        db.PayoutAccounts.Add(account);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            // The same form was sent twice. Stripe gave both the same account.
        }

        db.ChangeTracker.Clear();
        return account;
    }

    /// <summary>Finds out how a member's account stands, because they come back from Stripe.</summary>
    /// <returns>Whether Stripe answered.</returns>
    public async Task<bool> CheckAsync(Guid memberId, CancellationToken cancellationToken) =>
        await FindAsync(memberId, cancellationToken) is not { } account || await CheckAsync(account, cancellationToken);

    private async Task<bool> CheckAsync(PayoutAccount account, CancellationToken cancellationToken)
    {
        PayoutStatus? status = await provider.ReadStatusAsync(account.AccountId, cancellationToken);
        BankPayout? latest = status is null ? null : await provider.FindLatestPayoutAsync(account.AccountId, cancellationToken);
        await ChangeAsync(
            account.MemberId,
            current =>
            {
                DateTimeOffset now = clock.GetUtcNow();
                if (status is { } known && current.Update(known, latest, now))
                    Alert(current.MemberId, now);
                current.ScheduleCheck(now);
            },
            cancellationToken);
        return status is not null;
    }

    /// <summary>Does what is due: asks Stripe about accounts, passes money on, and closes the accounts of members who left.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        if (!provider.IsConfigured)
            return;

        DateTimeOffset now = clock.GetUtcNow();
        List<PayoutAccount> due = await db.PayoutAccounts.AsNoTracking().Where(account => account.NextCheckAtUtc <= now)
            .OrderBy(account => account.NextCheckAtUtc).Take(BatchSize).ToListAsync(cancellationToken);
        foreach (PayoutAccount account in due)
            if (account.MustClose)
                await CloseAsync(account, cancellationToken);
            else
                await CheckAsync(account, cancellationToken);

        // Once a transfer was tried, find out what became of it, even if the account stopped since.
        var waiting = await (
                from exchange in db.Exchanges.Where(IsWaiting)
                join account in db.PayoutAccounts on exchange.Request.SharerId equals account.MemberId
                where exchange.Payment!.NextTransferAtUtc == null
                    ? account.Status == PayoutStatus.Ready
                    : exchange.Payment.NextTransferAtUtc <= now
                orderby exchange.Payment!.NextTransferAtUtc, exchange.Payment!.PaidAtUtc
                select new { exchange.Id, Account = account })
            .AsNoTracking().Take(BatchSize).ToListAsync(cancellationToken);
        foreach (var payment in waiting)
            await PassOnAsync(payment.Id, payment.Account, cancellationToken);
    }

    private async Task PassOnAsync(Guid exchangeId, PayoutAccount account, CancellationToken cancellationToken)
    {
        PayoutTransfer? transfer = null;
        bool wasTried = false;
        DateTimeOffset now = clock.GetUtcNow();
        // Saved first, so that if we never hear back, the next try knows that the money may be gone.
        bool isOurs = await writer.ChangeAsync(
            exchangeId,
            exchange =>
            {
                if (exchange.Payment is not { PaidAtUtc: not null, TransferId: null } payment || payment.NextTransferAtUtc > now)
                    return false;

                wasTried = payment.NextTransferAtUtc is not null;
                // A refund since the last try makes their part smaller. First find out whether they got the old one.
                if ((wasTried ? payment.TransferCents : payment.ShareCents) is not { } cents || cents <= 0)
                    return false;

                transfer = new(exchangeId, cents, payment.SessionId!, account.AccountId);
                payment.TransferCents = cents;
                payment.NextTransferAtUtc = now + RetryAfter;
                return true;
            },
            cancellationToken);
        if (!isOurs)
            return;

        // Stripe repeats its answer to a key, also when it was no. The next try needs another one.
        TransferResult result = wasTried
            ? await provider.FindTransferAsync(transfer!, cancellationToken)
            : await provider.SendTransferAsync(
                transfer!, $"sharing-transfer-{exchangeId:N}-{now.ToUnixTimeSeconds()}", cancellationToken);
        if (result.Outcome == TransferOutcome.Unknown)
            return;
        if (result.Outcome == TransferOutcome.NotSent && !wasTried)
        {
            logger.LogError("Stripe refused the transfer for {ExchangeId}", exchangeId);
            // Most likely, Stripe now needs something from the sharer. This tells them.
            await CheckAsync(account, cancellationToken);
            return;
        }

        await writer.ChangeAsync(
            exchangeId,
            exchange =>
            {
                if (exchange.Payment is not { TransferId: null } payment)
                    return false;

                if (result.Id is { } id)
                    payment.PassOn(id, clock.GetUtcNow());
                else
                    payment.NextTransferAtUtc = null; // so that the next run sends what is theirs by then
                return true;
            },
            cancellationToken);
        if (result.Outcome == TransferOutcome.Sent)
            await ChangeAsync(account.MemberId, current => current.Watch(clock.GetUtcNow()), cancellationToken);
    }

    /// <summary>Closes a member's account at Stripe, because they left. Safe to repeat.</summary>
    public Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        return db.PayoutAccounts.Where(account => account.MemberId == memberId)
            .ExecuteUpdateAsync(
                update => update.SetProperty(account => account.MustClose, true)
                    .SetProperty(account => account.NextCheckAtUtc, now),
                cancellationToken);
    }

    /// <summary>Stripe refuses while the last money is on its way to the member's bank. Then it is tried again a day later.</summary>
    private async Task CloseAsync(PayoutAccount account, CancellationToken cancellationToken)
    {
        IQueryable<PayoutAccount> closing = db.PayoutAccounts.Where(row => row.MemberId == account.MemberId);
        if (await provider.CloseAccountAsync(account.AccountId, cancellationToken))
        {
            await closing.ExecuteDeleteAsync(cancellationToken);
            return;
        }

        DateTimeOffset tomorrow = clock.GetUtcNow().AddDays(1);
        await closing.ExecuteUpdateAsync(
            update => update.SetProperty(row => row.NextCheckAtUtc, tomorrow), cancellationToken);
    }

    private Task<PayoutAccount?> FindAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.PayoutAccounts.AsNoTracking()
            .SingleOrDefaultAsync(account => account.MemberId == memberId && !account.MustClose, cancellationToken);

    private Task<bool> ChangeAsync(Guid memberId, Action<PayoutAccount> change, CancellationToken cancellationToken) =>
        writer.TrySaveAndDeliverAsync(
            async () =>
            {
                if (await db.PayoutAccounts.SingleOrDefaultAsync(
                        account => account.MemberId == memberId && !account.MustClose, cancellationToken) is not { } account)
                    return false;

                change(account);
                return true;
            },
            cancellationToken);

    private void Alert(Guid memberId, DateTimeOffset now) =>
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = memberId, Kind = AlertKind.PayoutFailed, SubjectId = memberId, Title = "", CreatedAtUtc = now
        });
}
