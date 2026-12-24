using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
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
}

internal sealed class MemberExchanges(
    ExchangesDbContext db, Requests requests, ExchangeWriter exchanges, ListingUpdates listingUpdates) : IMemberExchanges
{
    public async Task SuspendAsync(Guid memberId, Guid suspensionId, CancellationToken cancellationToken)
    {
        await requests.CloseForSuspendedAsync(memberId, cancellationToken);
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
}
