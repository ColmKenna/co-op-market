using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Sharing;

/// <summary>A listing without its photos' content.</summary>
internal sealed record ListingDetails(
    Guid Id, Guid MemberId, string Title, string Description, string Area, bool IsAvailable, DateTimeOffset PublishedAtUtc,
    IReadOnlyList<Guid> PhotoIds);

/// <param name="Id">The listing.</param>
/// <param name="MemberId">Who offers it.</param>
/// <param name="Title">What it is.</param>
/// <param name="Area">Roughly where it is.</param>
/// <param name="PhotoId">Its first photo.</param>
/// <param name="DistanceKm">To the whole kilometre, because both ends are only the middle of a town or village.</param>
internal sealed record NearbyListing(Guid Id, Guid MemberId, string Title, string Area, Guid PhotoId, int DistanceKm);

internal sealed class Listings(SharingDbContext db)
{
    public const int NearbyPageSize = 20;

    private const int DuplicatePrimaryKey = 2627;
    private const double EarthDiameterKm = 2 * 6371;
    private const double Radian = Math.PI / 180;

    public Task<ListingDetails?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        Details(db.Listings.Where(listing => listing.Id == id)).SingleOrDefaultAsync(cancellationToken);

    /// <summary>The member's listings, newest first, including any they marked unavailable.</summary>
    public Task<List<ListingDetails>> FindByMemberAsync(Guid memberId, CancellationToken cancellationToken) =>
        Details(db.Listings.Where(listing => listing.MemberId == memberId)
            .OrderByDescending(listing => listing.PublishedAtUtc)).ToListAsync(cancellationToken);

    /// <summary>Finds the available listings around a place, nearest first and then newest first.</summary>
    /// <param name="centre">The middle of the search.</param>
    /// <param name="radiusKm">How far to look.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>One page, and whether another one follows.</returns>
    public async Task<(IReadOnlyList<NearbyListing> Listings, bool HasMore)> FindNearbyAsync(
        Area centre, int radiusKm, int page, CancellationToken cancellationToken)
    {
        double latitude = centre.Latitude, longitude = centre.Longitude, shrink = Math.Cos(centre.Latitude * Radian);

        // The haversine formula, which SQL Server works out.
        var found = await db.Listings
            .Where(listing => listing.IsAvailable)
            .Select(listing => new
            {
                Listing = listing,
                DistanceKm = EarthDiameterKm * Math.Asin(Math.Sqrt(
                    Math.Pow(Math.Sin((listing.Area.Latitude - latitude) * Radian / 2), 2) +
                    (shrink * Math.Cos(listing.Area.Latitude * Radian) *
                     Math.Pow(Math.Sin((listing.Area.Longitude - longitude) * Radian / 2), 2))))
            })
            .Where(near => near.DistanceKm <= radiusKm)
            .OrderBy(near => near.DistanceKm)
            .ThenByDescending(near => near.Listing.PublishedAtUtc)
            .ThenBy(near => near.Listing.Id)
            .Skip((page - 1) * NearbyPageSize)
            .Take(NearbyPageSize + 1)
            .Select(near => new
            {
                near.Listing.Id,
                near.Listing.MemberId,
                near.Listing.Title,
                Area = near.Listing.Area.Name,
                PhotoId = near.Listing.Photos.OrderBy(photo => photo.Position).Select(photo => photo.Id).First(),
                near.DistanceKm
            })
            .ToListAsync(cancellationToken);

        return (
            [
                .. found.Take(NearbyPageSize).Select(near => new NearbyListing(
                    near.Id, near.MemberId, near.Title, near.Area, near.PhotoId, (int)Math.Round(near.DistanceKm)))
            ],
            found.Count > NearbyPageSize);
    }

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
