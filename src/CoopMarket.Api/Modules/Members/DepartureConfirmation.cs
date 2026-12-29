using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Ordering;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

/// <summary>
///     Confirms an unconfirmed departure by checking for unfinished orders and exchanges, hiding the member's
///     listings and business once confirmed, or deleting the unconfirmed row if blockers remain.
/// </summary>
internal sealed class DepartureConfirmation(
    MembersDbContext db,
    IMemberExchanges exchanges,
    IOrderingDirectory ordering,
    MemberVisibility visibility,
    TimeProvider clock)
{
    /// <summary>
    ///     Withdraws the member's open requests if nothing else is unfinished, and otherwise lets the member carry on. The
    ///     departure is saved before, so the member can't start anything new meanwhile.
    /// </summary>
    public async Task<bool> ConfirmAsync(Departure departure, CancellationToken cancellationToken)
    {
        IQueryable<Departure> unconfirmed = db.Departures.Where(
            waiting => waiting.AccountId == departure.AccountId && waiting.ConfirmedAtUtc == null);
        // Ask about orders first, because exchanges withdraw what is still waiting once nothing else is unfinished.
        if (await ordering.HasUnfinishedAsync(departure.MemberId, cancellationToken) ||
            !await exchanges.TryLeaveAsync(departure.MemberId, cancellationToken))
        {
            await unconfirmed.ExecuteDeleteAsync(cancellationToken);
            return false;
        }

        DateTimeOffset now = clock.GetUtcNow();
        await unconfirmed.ExecuteUpdateAsync(
            update => update.SetProperty(waiting => waiting.ConfirmedAtUtc, now), cancellationToken);
        await visibility.SetHiddenAsync(departure.MemberId, isHidden: true, cancellationToken);
        return true;
    }
}
