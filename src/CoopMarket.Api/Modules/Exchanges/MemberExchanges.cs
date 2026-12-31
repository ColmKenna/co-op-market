using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Moderation;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What the Members module may do with everything that a member arranges.</summary>
internal interface IMemberExchanges
{
    /// <summary>
    ///     Closes what a suspended member arranges, except loans that have started, and tells the other members. Safe to
    ///     repeat.
    /// </summary>
    Task SuspendAsync(Guid memberId, Guid suspensionId, CancellationToken cancellationToken);

    /// <summary>
    ///     Withdraws and closes the open requests of a member who is leaving, all at once, and tells the other members. Call
    ///     it once the member can't start anything new. Safe to repeat.
    /// </summary>
    /// <returns>Whether nothing is left to finish. Otherwise nothing changed.</returns>
    Task<bool> TryLeaveAsync(Guid memberId, CancellationToken cancellationToken);

    /// <summary>Closes the requests between two members that nobody accepted yet. What they arrange carries on. Safe to repeat.</summary>
    Task CloseForBlockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken);

    /// <summary>
    ///     Deletes what a member who left wrote to others. Finished exchanges, agreed terms, how claims were settled and reviews stay. Safe to repeat.
    /// </summary>
    Task EraseAsync(Guid memberId, CancellationToken cancellationToken);

    /// <summary>Whether the member has completed at least one exchange as sharer or seeker.</summary>
    Task<bool> HasCompletedExchangeAsync(Guid memberId, CancellationToken cancellationToken);
}

internal sealed class MemberExchanges(
    ExchangesDbContext db, Requests requests, ExchangeWriter exchanges, ListingUpdates listingUpdates, Claims claims,
    IReportedConversations reports, Payouts payouts) : IMemberExchanges
{
    public async Task SuspendAsync(Guid memberId, Guid suspensionId, CancellationToken cancellationToken)
    {
        await requests.CloseForUnavailableAsync(memberId, cancellationToken);
        List<Guid> loans = await db.Exchanges
            .Where(loan => loan.Status == ExchangeStatus.OnLoan && loan.ToldOfSuspensionId != suspensionId &&
                           (loan.Request.SeekerId == memberId || loan.Request.SharerId == memberId))
            .Select(loan => loan.Id).ToListAsync(cancellationToken);
        foreach (Guid id in loans)
            await exchanges.ChangeAsync(
                id,
                loan =>
                {
                    if (loan.Status != ExchangeStatus.OnLoan)
                        return false;

                    loan.ToldOfSuspensionId = suspensionId;
                    exchanges.AlertOther(loan, memberId, AlertKind.MemberSuspended);
                    return true;
                },
                cancellationToken);
        await listingUpdates.ApplyAsync(cancellationToken);
    }

    public Task CloseForBlockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken) =>
        requests.CloseForBlockAsync(blockerId, blockedId, cancellationToken);

    public Task<bool> TryLeaveAsync(Guid memberId, CancellationToken cancellationToken) =>
        requests.TryCloseForLeavingAsync(memberId, cancellationToken);

    public Task<bool> HasCompletedExchangeAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Exchanges.AsNoTracking()
            .AnyAsync(
                exchange => exchange.Status == ExchangeStatus.Completed &&
                            (exchange.Request.SeekerId == memberId || exchange.Request.SharerId == memberId),
                cancellationToken);

    public async Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
    {
        // Someone may have asked at the very moment that the member left.
        await requests.CloseForUnavailableAsync(memberId, cancellationToken);
        await listingUpdates.ApplyAsync(cancellationToken);
        await claims.EraseAsync(memberId, cancellationToken);
        await payouts.EraseAsync(memberId, cancellationToken);

        await db.Requests.Where(request => request.SeekerId == memberId)
            .ExecuteUpdateAsync(
                update => update.SetProperty(request => request.Purpose, "").SetProperty(request => request.Timing, ""),
                cancellationToken);
        await db.Exchanges.Where(exchange => exchange.ClosedById == memberId)
            .ExecuteUpdateAsync(update => update.SetProperty(exchange => exchange.CloseReason, (string?)null), cancellationToken);
        // Where they met is often the address of one of them.
        await db.Exchanges
            .Where(exchange => exchange.HandoverPlan != null &&
                               (exchange.Request.SeekerId == memberId || exchange.Request.SharerId == memberId))
            .ExecuteUpdateAsync(update => update.SetProperty(exchange => exchange.HandoverPlan!.Place, ""), cancellationToken);
        await db.Messages
            .Where(message => message.AuthorId == memberId && !message.IsDeleted &&
                              !db.Exchanges.Any(exchange => exchange.Id == message.ExchangeId && exchange.AgreedId == message.Id))
            .ExecuteUpdateAsync(
                update => update.SetProperty(message => message.IsDeleted, true).SetProperty(message => message.MustErase, true),
                cancellationToken);
        await EraseMessagesAsync(cancellationToken);
    }

    /// <summary>Erases the messages of members who left, except in a conversation that a moderator still has to decide about.</summary>
    public async Task EraseMessagesAsync(CancellationToken cancellationToken)
    {
        List<Guid> waiting = await db.Messages.Where(message => message.MustErase)
            .Select(message => message.ExchangeId).Distinct().ToListAsync(cancellationToken);
        if (waiting.Count == 0)
            return;

        Guid[] ready = [.. waiting.Except(await reports.FindOpenAsync(waiting, cancellationToken))];
        await db.Messages.Where(message => message.MustErase && ready.Contains(message.ExchangeId))
            .ExecuteUpdateAsync(
                update => update.SetProperty(message => message.Text, "")
                    .SetProperty(message => message.InReturn, (string?)null)
                    .SetProperty(message => message.ReturnBy, (DateOnly?)null)
                    .SetProperty(message => message.AmountCents, (int?)null)
                    .SetProperty(message => message.PlatformShareCents, (int?)null)
                    .SetProperty(message => message.MustErase, false),
                cancellationToken);
    }
}
