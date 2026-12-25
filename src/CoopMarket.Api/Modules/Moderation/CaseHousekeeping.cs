using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Sharing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>Scheduled moderation cleanup and deferred listing takedowns.</summary>
internal sealed class CaseHousekeeping(
    ModerationDbContext db, IListingDirectory listings, IOpenRequests requests, AlertSender<ModerationDbContext> alerts,
    IOptions<ModerationOptions> options, TimeProvider clock, ILogger<CaseHousekeeping> logger)
{
    /// <summary>
    ///     Removes the listings that moderators decided on, forgets old cases, and delivers any alerts that are still
    ///     waiting.
    /// </summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        await RemoveListingsAsync(cancellationToken);
        DateTimeOffset cutoff = clock.GetUtcNow().AddYears(-options.Value.HistoryYears);
        await db.Cases.Where(moderated => moderated.ClosedAtUtc < cutoff && !moderated.MustRemoveListing)
            .ExecuteDeleteAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
    }

    /// <summary>A failure is only logged, because the job that runs every minute tries again.</summary>
    public async Task RemoveListingsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var waiting = await db.Cases.Where(moderated => moderated.MustRemoveListing)
                .Select(moderated => new { moderated.Id, ListingId = moderated.SubjectId }).ToListAsync(cancellationToken);
            foreach (var moderated in waiting)
            {
                await listings.TakeDownAsync(moderated.ListingId, cancellationToken);
                // Nobody can ask for it any more, so this misses nothing.
                await requests.CloseForRemovedListingAsync(moderated.ListingId, cancellationToken);
                await db.Cases.Where(done => done.Id == moderated.Id).ExecuteUpdateAsync(
                    update => update.SetProperty(done => done.MustRemoveListing, false), cancellationToken);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(error, "Listings are waiting to be removed");
        }
    }
}
