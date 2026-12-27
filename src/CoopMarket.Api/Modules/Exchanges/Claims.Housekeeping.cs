using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

internal sealed partial class Claims
{
    /// <summary>How many years a claim is kept after it closed.</summary>
    private const int YearsKept = 6;

    /// <summary>
    ///     Deletes what a member who left said and sent about claims. What the two members agreed stays. Safe to repeat.
    /// </summary>
    public async Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
    {
        // An open claim keeps both members from leaving, unless it was raised at that very moment.
        List<Guid> open = await db.Claims
            .Where(claim => claim.ClosedAtUtc == null && claim.Exchange.Request.SharerId == memberId)
            .Select(claim => claim.Id).ToListAsync(cancellationToken);
        foreach (Guid id in open)
            await WithdrawAsync(id, cancellationToken);

        await db.ClaimPhotos.Where(photo => db.ClaimStatements.Any(
                statement => statement.Id == photo.StatementId && statement.AuthorId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.ClaimStatements.Where(statement => statement.AuthorId == memberId).ExecuteUpdateAsync(
            update => update.SetProperty(statement => statement.Text, "").SetProperty(statement => statement.IsDeleted, true),
            cancellationToken);
        await db.Claims.Where(claim => claim.Exchange.Request.SharerId == memberId && claim.Status != ClaimStatus.Settled)
            .ExecuteUpdateAsync(update => update.SetProperty(claim => claim.Wanted, ""), cancellationToken);
    }

    /// <summary>Deletes claims that closed long ago, with everything in them.</summary>
    public Task DeleteOldAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset limit = clock.GetUtcNow().AddYears(-YearsKept);
        return db.Claims.Where(claim => claim.ClosedAtUtc < limit).ExecuteDeleteAsync(cancellationToken);
    }
}
