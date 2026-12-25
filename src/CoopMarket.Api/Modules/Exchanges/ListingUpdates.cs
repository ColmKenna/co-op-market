using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Makes listings follow what happens to their exchanges.</summary>
internal sealed class ListingUpdates(
    ExchangesDbContext db, IListingDirectory listings, Requests requests, ILogger<ListingUpdates> logger)
{
    /// <summary>
    ///     Updates every listing that is waiting for it. A failure is only logged, because the job that runs every
    ///     minute tries again.
    /// </summary>
    public async Task ApplyAsync(CancellationToken cancellationToken)
    {
        try
        {
            var waiting = await db.Exchanges.Where(exchange => exchange.MustUpdateListing)
                .Select(exchange => new { exchange.Id, exchange.Status, exchange.Request.ListingKind, exchange.Request.ListingId }).ToListAsync(cancellationToken);
            foreach (var exchange in waiting)
            {
                switch (exchange.Status)
                {
                    case ExchangeStatus.OnLoan:
                        await listings.LendAsync(exchange.ListingId, exchange.Id, cancellationToken);
                        break;
                    case ExchangeStatus.Completed when exchange.ListingKind == ListingKind.Produce:
                        await listings.CloseAsync(exchange.ListingId, cancellationToken);
                        await requests.CloseUnansweredAsync(exchange.ListingId, cancellationToken);
                        break;
                    case ExchangeStatus.NotReturned:
                        await listings.CloseAsync(exchange.ListingId, cancellationToken);
                        await listings.ReleaseAsync(exchange.ListingId, exchange.Id, cancellationToken);
                        break;
                    default:
                        await listings.ReleaseAsync(exchange.ListingId, exchange.Id, cancellationToken);
                        break;
                }

                await db.Exchanges.Where(updated => updated.Id == exchange.Id && updated.Status == exchange.Status).ExecuteUpdateAsync(
                    update => update.SetProperty(updated => updated.MustUpdateListing, false), cancellationToken);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(error, "Listings are waiting to follow their exchanges");
        }
    }
}
