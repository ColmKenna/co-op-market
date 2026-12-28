using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Sharing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>Scheduled moderation cleanup and deferred takedowns.</summary>
internal sealed class CaseHousekeeping(
    ModerationDbContext db, IListingDirectory listings, IOpenRequests requests, IRatings ratings, AlertSender<ModerationDbContext> alerts,
    IOptions<ModerationOptions> options, TimeProvider clock, ILogger<CaseHousekeeping> logger)
{
    /// <summary>
    ///     Removes the listings and ratings that moderators decided on, forgets old cases, and delivers any alerts that are still
    ///     waiting.
    /// </summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        await RemoveReportedAsync(cancellationToken);
        DateTimeOffset cutoff = clock.GetUtcNow().AddYears(-options.Value.HistoryYears);
        await db.Cases.Where(moderated => moderated.ClosedAtUtc < cutoff && !moderated.MustRemoveListing)
            .ExecuteDeleteAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
    }

    /// <summary>A failure is only logged, because the job that runs every minute tries again.</summary>
    public async Task RemoveReportedAsync(CancellationToken cancellationToken)
    {
        try
        {
            var waiting = await db.Cases.Where(moderated => moderated.MustRemoveListing)
                .Select(moderated => new { moderated.Id, moderated.SubjectType, moderated.SubjectId }).ToListAsync(cancellationToken);
            foreach (var moderated in waiting)
            {
                if (moderated.SubjectType == ReportSubject.Rating)
                {
                    await ratings.TakeDownAsync(moderated.SubjectId, cancellationToken);
                }
                else
                {
                    await listings.TakeDownAsync(moderated.SubjectId, cancellationToken);
                    // Nobody can ask for it any more, so this misses nothing.
                    await requests.CloseForRemovedListingAsync(moderated.SubjectId, cancellationToken);
                }

                await db.Cases.Where(done => done.Id == moderated.Id).ExecuteUpdateAsync(
                    update => update.SetProperty(done => done.MustRemoveListing, false), cancellationToken);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(error, "Listings or ratings are waiting to be removed");
        }
    }
}
