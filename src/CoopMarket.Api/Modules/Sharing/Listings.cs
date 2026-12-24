using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Sharing;

/// <summary>A listing without its photos' content.</summary>
internal sealed record ListingDetails(
    Guid Id, Guid MemberId, string Title, string Description, string Area, bool IsAvailable, DateTimeOffset PublishedAtUtc,
    IReadOnlyList<Guid> PhotoIds);

internal sealed class Listings(SharingDbContext db)
{
    private const int DuplicatePrimaryKey = 2627;

    public Task<ListingDetails?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        Details(db.Listings.Where(listing => listing.Id == id)).SingleOrDefaultAsync(cancellationToken);

    /// <summary>The member's listings, newest first, including any they marked unavailable.</summary>
    public Task<List<ListingDetails>> FindByMemberAsync(Guid memberId, CancellationToken cancellationToken) =>
        Details(db.Listings.Where(listing => listing.MemberId == memberId)
            .OrderByDescending(listing => listing.PublishedAtUtc)).ToListAsync(cancellationToken);

    public Task<byte[]?> FindPhotoAsync(Guid listingId, Guid photoId, CancellationToken cancellationToken) =>
        db.Photos.Where(photo => photo.Id == photoId && photo.ListingId == listingId)
            .Select(photo => photo.Content).SingleOrDefaultAsync(cancellationToken);

    /// <summary>Publishes the listing. If one with this ID exists, nothing changes.</summary>
    public async Task PublishAsync(Listing listing, CancellationToken cancellationToken)
    {
        db.Listings.Add(listing);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicatePrimaryKey })
        {
            // The same form was sent twice.
        }
    }

    public Task SetAvailabilityAsync(Guid id, bool isAvailable, CancellationToken cancellationToken) =>
        db.Listings.Where(listing => listing.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(listing => listing.IsAvailable, isAvailable), cancellationToken);

    /// <summary>Deletes the listing and its photos.</summary>
    public Task DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        db.Listings.Where(listing => listing.Id == id).ExecuteDeleteAsync(cancellationToken);

    private static IQueryable<ListingDetails> Details(IQueryable<Listing> listings) =>
        listings.Select(listing => new ListingDetails(
            listing.Id, listing.MemberId, listing.Title, listing.Description, listing.Area.Name, listing.IsAvailable,
            listing.PublishedAtUtc,
            listing.Photos.OrderBy(photo => photo.Position).Select(photo => photo.Id).ToList()));
}
