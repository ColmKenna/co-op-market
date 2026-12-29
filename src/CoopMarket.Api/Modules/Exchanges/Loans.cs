using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What changes hands, and when it is due back.</summary>
internal sealed class Loans(ExchangesDbContext db, ExchangeWriter exchanges, ListingUpdates listingUpdates, TimeProvider clock)
{
    internal const int BatchSize = 100;

    private const int MaxAttempts = 5;

    /// <summary>Today's date in Ireland, where every member is.</summary>
    public DateOnly Today => Ireland.Today(clock);

    /// <summary>
    ///     Records that a member says it changed hands. When the other one said so before, the loan starts, or the
    ///     exchange completes when nothing comes back.
    /// </summary>
    /// <param name="id">The exchange.</param>
    /// <param name="termsId">The agreed terms that the member saw. They confirm nothing else.</param>
    /// <param name="memberId">Who says so.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>
    ///     Whether it is recorded. It isn't when other terms apply now, when the return date has passed, or when the
    ///     exchange has ended.
    /// </returns>
    public async Task<bool> ConfirmHandoverAsync(Guid id, Guid termsId, Guid memberId, CancellationToken cancellationToken)
    {
        // Both members often confirm at the same moment, so whoever comes second tries again.
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            HandoverCheck check = await CheckHandoverAsync(id, termsId, memberId, cancellationToken);
            if (check.State != HandoverState.Ready)
                return check.State == HandoverState.AlreadyConfirmed;

            if (await exchanges.ChangeAsync(
                    id,
                    current => TryApplyHandover(current, termsId, memberId, check.ReturnBy, check.Today),
                    cancellationToken))
            {
                await listingUpdates.ApplyAsync(cancellationToken);
                return true;
            }
        }

        return false;
    }

    /// <summary>Takes back what a member said by mistake.</summary>
    /// <returns>Whether the exchange waits for them again. It doesn't once the other member has confirmed as well.</returns>
    public Task<bool> TakeBackHandoverAsync(Guid id, Guid memberId, CancellationToken cancellationToken) =>
        exchanges.ChangeAsync(
            id,
            exchange =>
            {
                if (exchange.Status != ExchangeStatus.Agreed)
                    return false;

                exchange.Confirm(memberId, null);
                return true;
            },
            cancellationToken);

    /// <summary>Closes a loan, because its owner says that the item is back. It is then offered to others again.</summary>
    /// <returns>Whether it is closed now. It isn't when it never changed hands.</returns>
    public async Task<bool> ReturnAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await ChangeLoanAsync(
                id,
                (loan, _) =>
                {
                    loan.Return(clock.GetUtcNow());
                    exchanges.AlertOther(loan, loan.Request.SharerId, AlertKind.ItemReturned);
                    return true;
                },
                cancellationToken))
        {
            await listingUpdates.ApplyAsync(cancellationToken);
            return true;
        }

        // The same click may have been sent twice.
        return await db.Exchanges.AnyAsync(exchange => exchange.Id == id && exchange.ReturnedAtUtc != null, cancellationToken);
    }

    /// <summary>Closes a loan, because its owner says that the item isn't coming back. It is then no longer offered. Safe to repeat.</summary>
    /// <returns>Whether it is closed so. It can't be before a claim about it was dealt with.</returns>
    public async Task<bool> GiveUpAsync(Guid exchangeId, CancellationToken cancellationToken)
    {
        List<Claim> raised = await db.Claims.AsNoTracking().Where(claim => claim.ExchangeId == exchangeId)
            .ToListAsync(cancellationToken);
        if (await exchanges.ChangeAsync(
                exchangeId,
                exchange =>
                {
                    if (!Claims.CanGiveUp(exchange, raised))
                        return false;

                    exchange.GiveUp(clock.GetUtcNow());
                    exchanges.Alert(exchange, exchange.Request.SharerId, kind: null);
                    exchanges.AlertOther(exchange, exchange.Request.SharerId, AlertKind.LoanGivenUp);
                    return true;
                },
                cancellationToken))
        {
            await listingUpdates.ApplyAsync(cancellationToken);
            return true;
        }

        return await db.Exchanges.AnyAsync(
            exchange => exchange.Id == exchangeId && exchange.Status == ExchangeStatus.NotReturned, cancellationToken);
    }

    /// <summary>Gives the borrower more time, whether or not the loan is overdue.</summary>
    /// <returns>Whether the loan ends on that day now. It can't end sooner than before, and must still be running.</returns>
    public async Task<bool> ExtendAsync(Guid id, DateOnly due, CancellationToken cancellationToken) =>
        await ChangeLoanAsync(
            id,
            (loan, today) =>
            {
                if (due <= loan.DueOn || due < today)
                    return false;

                loan.Extend(due, today);
                exchanges.AlertOther(loan, loan.Request.SharerId, AlertKind.LoanExtended);
                return true;
            },
            cancellationToken) ||
        await db.Exchanges.AnyAsync(
            exchange => exchange.Id == id && exchange.Status == ExchangeStatus.OnLoan && exchange.DueOn == due, cancellationToken);

    /// <summary>Asks the owner for more time, whether or not the loan is overdue. It takes the place of what the borrower asked before.</summary>
    /// <returns>Whether that waits for the owner's answer now. It doesn't unless it is later than the last day, or when the loan ended.</returns>
    public async Task<bool> AskForTimeAsync(Guid id, DateOnly due, CancellationToken cancellationToken) =>
        await exchanges.ChangeAsync(
            id,
            loan =>
            {
                if (loan.Status != ExchangeStatus.OnLoan || due <= loan.DueOn || due < Today || loan.AskedDueOn == due)
                    return false;

                loan.AskedDueOn = due;
                exchanges.AlertOther(loan, loan.Request.SeekerId, AlertKind.MoreTimeAsked);
                return true;
            },
            cancellationToken) ||
        // The same form may have been sent twice.
        await db.Exchanges.AnyAsync(exchange => exchange.Id == id && exchange.AskedDueOn == due, cancellationToken);

    /// <summary>Says no to more time. The last day stays as it is.</summary>
    /// <param name="id">The exchange.</param>
    /// <param name="due">What the owner saw that the borrower asks for. They decline nothing else.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether nothing waits for an answer now, and the loan doesn't run until that day.</returns>
    public async Task<bool> DeclineTimeAsync(Guid id, DateOnly due, CancellationToken cancellationToken) =>
        await exchanges.ChangeAsync(
            id,
            loan =>
            {
                if (loan.AskedDueOn != due)
                    return false;

                loan.AskedDueOn = null;
                exchanges.AlertOther(loan, loan.Request.SharerId, AlertKind.MoreTimeDeclined);
                return true;
            },
            cancellationToken) ||
        // The same click may have been sent twice.
        await db.Exchanges.AnyAsync(
            exchange => exchange.Id == id && exchange.Status == ExchangeStatus.OnLoan && exchange.AskedDueOn == null &&
                        exchange.DueOn < due,
            cancellationToken);

    /// <summary>Makes a change by the owner to a loan that is running, and settles what was urgent for them about it.</summary>
    private Task<bool> ChangeLoanAsync(Guid id, Func<Exchange, DateOnly, bool> change, CancellationToken cancellationToken) =>
        exchanges.ChangeAsync(
            id,
            exchange =>
            {
                if (exchange.Status != ExchangeStatus.OnLoan || !change(exchange, Today))
                    return false;

                exchanges.Alert(exchange, exchange.Request.SharerId, kind: null);
                return true;
            },
            cancellationToken);

    /// <summary>Everything the member has on loan, soonest due first.</summary>
    public Task<List<Exchange>> FindBorrowedAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Exchanges.AsNoTracking().Include(exchange => exchange.Request)
            .Where(exchange => exchange.Request.SeekerId == memberId && exchange.Status == ExchangeStatus.OnLoan)
            .OrderBy(exchange => exchange.DueOn).ThenBy(exchange => exchange.Id).ToListAsync(cancellationToken);

    public Task<bool> HasOverdueAsync(Guid memberId, CancellationToken cancellationToken)
    {
        DateOnly today = Today;
        return db.Exchanges.AnyAsync(
            exchange => exchange.Request.SeekerId == memberId && exchange.Status == ExchangeStatus.OnLoan && exchange.DueOn < today,
            cancellationToken);
    }

    /// <summary>Reminds borrowers whose loans are about to end, and tells both members once a loan is overdue.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        DateOnly today = Today;
        var active = db.Exchanges.Include(e => e.Request).Where(e => e.Status == ExchangeStatus.OnLoan);
        var due = await active.Where(e => !e.IsOverdueAlertSent && e.DueOn < today)
            .OrderBy(e => e.DueOn).ThenBy(e => e.Id).Take(BatchSize).ToListAsync(cancellationToken);
        if (due.Count < BatchSize)
        {
            var reminders = await active.Where(e => e.RemindOn != null && e.RemindOn <= today)
                .OrderBy(e => e.RemindOn).ThenBy(e => e.Id).Take(BatchSize).ToListAsync(cancellationToken);
            due = [.. due.Concat(reminders).DistinctBy(e => e.Id)
                .OrderBy(e => e.DueOn).ThenBy(e => e.Id).Take(BatchSize)];
        }
        await exchanges.ChangeBatchAsync(
            due,
            exchange =>
            {
                bool mustRemind = exchange.RemindOn <= today;
                if (exchange.IsOverdue(today) && !exchange.IsOverdueAlertSent)
                {
                    exchange.IsOverdueAlertSent = true;
                    exchanges.Alert(exchange, exchange.Request.SeekerId, AlertKind.BorrowedOverdue);
                    exchanges.Alert(exchange, exchange.Request.SharerId, AlertKind.LentOverdue);
                }
                else if (mustRemind)
                    exchanges.Alert(exchange, exchange.Request.SeekerId, AlertKind.LoanDueSoon);
                else
                    return false;

                exchange.RemindOn = null;
                return true;
            },
            cancellationToken);
    }

    private async Task<HandoverCheck> CheckHandoverAsync(Guid id, Guid termsId, Guid memberId, CancellationToken cancellationToken)
    {
        Exchange? exchange = await db.Exchanges.AsNoTracking().Include(exchange => exchange.Request)
            .SingleOrDefaultAsync(exchange => exchange.Id == id, cancellationToken);
        if (exchange is null || exchange.AgreedId != termsId || exchange.AwaitingPayment)
            return new(HandoverState.Rejected, default, null);
        if (exchange.ConfirmedAtUtc(memberId) is not null)
            return new(HandoverState.AlreadyConfirmed, default, null); // the same click, sent twice

        DateOnly today = Today;
        DateOnly? returnBy = await db.Messages.Where(message => message.Id == termsId)
            .Select(message => message.ReturnBy).SingleAsync(cancellationToken);
        if (exchange.Status != ExchangeStatus.Agreed || returnBy < today)
            return new(HandoverState.Rejected, default, null);

        return new(HandoverState.Ready, today, returnBy);
    }

    private bool TryApplyHandover(Exchange current, Guid termsId, Guid memberId, DateOnly? returnBy, DateOnly today)
    {
        if (current.Status != ExchangeStatus.Agreed || current.AgreedId != termsId || current.AwaitingPayment)
            return false;

        AlertKind alert = AlertKind.HandoverConfirmed;
        if (current.Confirm(memberId, clock.GetUtcNow()))
        {
            current.HandOver(returnBy, today);
            alert = returnBy is null ? AlertKind.ProduceCollected : AlertKind.LoanStarted;
        }

        exchanges.AlertOther(current, memberId, alert);
        return true;
    }

    private enum HandoverState
    {
        Rejected,
        AlreadyConfirmed,
        Ready
    }

    private readonly record struct HandoverCheck(HandoverState State, DateOnly Today, DateOnly? ReturnBy);
}
