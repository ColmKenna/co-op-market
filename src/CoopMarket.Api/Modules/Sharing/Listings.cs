using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Sharing;

/// <summary>A listing without its photos' content.</summary>
/// <param name="IsAvailable">Whether its owner offers it and it isn't promised to anyone.</param>
/// <param name="IsPromised">Whether two members agreed on it.</param>
/// <param name="IsOnLoan">Whether it also changed hands.</param>
/// <param name="IsHidden">Whether its owner is suspended, so that nobody else may see it.</param>
internal sealed record ListingDetails(
    Guid Id, Guid MemberId, ListingKind Kind, string Title, string Description, string? Quantity, DateOnly? UseBy,
    string Area, bool IsAvailable, bool IsPromised, bool IsOnLoan, DateTimeOffset PublishedAtUtc, IReadOnlyList<Guid> PhotoIds,
    bool IsHidden);

/// <param name="Id">The listing.</param>
/// <param name="MemberId">Who offers it.</param>
/// <param name="Kind">Whether it is lent or given away.</param>
/// <param name="Title">What it is.</param>
/// <param name="Quantity">How much produce there is.</param>
/// <param name="UseBy">The last day the produce is good.</param>
/// <param name="Area">Roughly where it is.</param>
/// <param name="PhotoId">Its first photo.</param>
/// <param name="IsOnLoan">Whether someone has it, so that nobody can ask for it.</param>
/// <param name="DistanceKm">To the whole kilometre, because both ends are only the middle of a town or village.</param>
internal sealed record NearbyListing(
    Guid Id, Guid MemberId, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string Area, Guid PhotoId,
    bool IsOnLoan, int DistanceKm);

/// <summary>Criteria for searching nearby listings.</summary>
/// <param name="Centre">The middle of the search.</param>
/// <param name="RadiusKm">How far to look.</param>
/// <param name="Kind">What to look for, or null for everything.</param>
/// <param name="AvailableOnly">Whether to leave out items on loan as well.</param>
/// <param name="HiddenOwners">The members whose listings are left out.</param>
/// <param name="Page">Counted from 1.</param>
internal sealed record NearbySearchQuery(
    Area Centre, int RadiusKm, ListingKind? Kind, bool AvailableOnly, IReadOnlyCollection<Guid> HiddenOwners, int Page);

/// <summary>One listing on a member's profile.</summary>
/// <param name="IsAvailable">Whether its owner offers it and it isn't promised to anyone.</param>
/// <param name="IsOnLoan">Whether someone has it.</param>
/// <param name="UseBy">The last day the produce is good, or null for an item.</param>
/// <param name="PhotoId">Its first photo.</param>
internal sealed record ListingSummary(
    Guid Id, ListingKind Kind, string Title, string Area, bool IsAvailable, bool IsOnLoan, DateOnly? UseBy, Guid PhotoId);

internal sealed class Listings(SharingDbContext db, AlertSender<SharingDbContext> alerts, TimeProvider clock) : IListingDirectory
{
    public const int MemberPageSize = 20;
    public const int NearbyPageSize = 20;

    private const double EarthDiameterKm = 2 * 6371;
    private const double Radian = Math.PI / 180;

    /// <summary>Today's date in Ireland, where every member is.</summary>
    public DateOnly Today => Ireland.Today(clock);

    public Task<ListingDetails?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        Details(db.Listings.Where(listing => listing.Id == id)).SingleOrDefaultAsync(cancellationToken);

    async Task<ListingOffer?> IListingDirectory.FindAsync(Guid id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken) is { IsHidden: false } listing
            ? new ListingOffer(
                listing.Id, listing.MemberId, listing.Kind, listing.Title, listing.Description, listing.IsAvailable && !(listing.UseBy < Today))
            : null;

    async Task<bool> IListingDirectory.ReserveAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) =>
        await db.Listings
            .Where(listing => listing.Id == id && (listing.PromisedTo == null || listing.PromisedTo == exchangeId))
            .ExecuteUpdateAsync(update => update.SetProperty(listing => listing.PromisedTo, exchangeId), cancellationToken) == 1;

    Task IListingDirectory.LendAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) =>
        db.Listings.Where(listing => listing.Id == id && listing.PromisedTo == exchangeId)
            .ExecuteUpdateAsync(update => update.SetProperty(listing => listing.IsOnLoan, true), cancellationToken);

    Task IListingDirectory.CloseAsync(Guid id, CancellationToken cancellationToken) =>
        db.Listings.Where(listing => listing.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(listing => listing.IsAvailable, false), cancellationToken);

    Task IListingDirectory.ReleaseAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) =>
        db.Listings.Where(listing => listing.Id == id && listing.PromisedTo == exchangeId)
            .ExecuteUpdateAsync(
                update => update.SetProperty(listing => listing.PromisedTo, (Guid?)null).SetProperty(listing => listing.IsOnLoan, false),
                cancellationToken);

    Task IListingDirectory.TakeDownAsync(Guid id, CancellationToken cancellationToken) =>
        db.Listings.Where(listing => listing.Id == id).ExecuteDeleteAsync(cancellationToken);

    Task IListingDirectory.SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken) =>
        db.Listings.Where(listing => listing.MemberId == memberId && listing.IsHidden != isHidden)
            .ExecuteUpdateAsync(update => update.SetProperty(listing => listing.IsHidden, isHidden), cancellationToken);

    Task IListingDirectory.EraseAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Listings.Where(listing => listing.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);

    /// <returns>Who owns a hidden listing, or null when it isn't hidden.</returns>
    public Task<Guid?> FindHiddenOwnerAsync(Guid id, CancellationToken cancellationToken) =>
        db.Listings.Where(listing => listing.Id == id && listing.IsHidden)
            .Select(listing => (Guid?)listing.MemberId).SingleOrDefaultAsync(cancellationToken);

    /// <summary>One page of the member's listings, newest first, including any they marked unavailable.</summary>
    /// <param name="memberId">Whose listings to read.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="includeHidden">Whether to include listings hidden by a suspension.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>One page, and whether another one follows.</returns>
    public async Task<(IReadOnlyList<ListingSummary> Listings, bool HasMore)> FindByMemberAsync(
        Guid memberId, int page, bool includeHidden, CancellationToken cancellationToken)
    {
        List<ListingSummary> found = await db.Listings
            .Where(listing => listing.MemberId == memberId && (includeHidden || !listing.IsHidden))
            .OrderByDescending(listing => listing.PublishedAtUtc)
            .ThenBy(listing => listing.Id)
            .Skip((page - 1) * MemberPageSize)
            .Take(MemberPageSize + 1)
            .Select(listing => new ListingSummary(
                listing.Id,
                listing.Kind,
                listing.Title,
                listing.Area.Name,
                listing.IsAvailable && listing.PromisedTo == null,
                listing.IsOnLoan,
                listing.UseBy,
                listing.Photos.OrderBy(photo => photo.Position).Select(photo => photo.Id).First()))
            .ToListAsync(cancellationToken);

        return ([.. found.Take(MemberPageSize)], found.Count > MemberPageSize);
    }

    /// <summary>
    ///     Finds the listings around a place, nearest first and then newest first. Leaves out what its owner marked
    ///     unavailable, what is promised but not yet handed over, produce that is past its date, and what a suspension hides.
    /// </summary>
    /// <param name="query">The search centre, filters, and page.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>One page, and whether another one follows.</returns>
    public async Task<(IReadOnlyList<NearbyListing> Listings, bool HasMore)> FindNearbyAsync(
        NearbySearchQuery query, CancellationToken cancellationToken)
    {
        BoundingBox bounds = query.Centre.BoundingBoxFor(query.RadiusKm);
        IQueryable<Listing> candidates = FilterNearbyCandidates(query, bounds, Today);
        IQueryable<NearbyDistance> withDistance = WithDistanceKm(candidates, query.Centre);

        List<NearbyRow> found = await SelectNearbyPage(withDistance, query.RadiusKm, query.Page)
            .ToListAsync(cancellationToken);

        return ToNearbyPage(found);
    }

    public Task<bool> PhotoExistsAsync(Guid listingId, Guid photoId, CancellationToken cancellationToken) =>
        db.Photos.AnyAsync(photo => photo.Id == photoId && photo.ListingId == listingId, cancellationToken);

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
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            // The same form was sent twice.
        }
    }

    /// <summary>Saves a change to a listing, and tells the members who asked for it when anything is different.</summary>
    /// <param name="id">The listing.</param>
    /// <param name="change">Sets the new details.</param>
    /// <param name="removedPhotoIds">Photos of this listing to delete.</param>
    /// <param name="newPhotos">Photos to add after the others.</param>
    /// <param name="seekers">The members with an open request for it.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it was saved. It isn't when the listing or a photo was deleted at the same moment.</returns>
    public async Task<bool> EditAsync(
        Guid id, Action<Listing> change, IEnumerable<Guid> removedPhotoIds, IReadOnlyList<byte[]> newPhotos,
        IEnumerable<Guid> seekers, CancellationToken cancellationToken)
    {
        if (await db.Listings.SingleOrDefaultAsync(listing => listing.Id == id, cancellationToken) is not { } listing)
            return false;

        change(listing);
        int nextPosition = 1 + (await db.Photos.Where(photo => photo.ListingId == id)
            .MaxAsync(photo => (int?)photo.Position, cancellationToken) ?? 0);

        // Deleted by ID, so that their content isn't read first.
        db.Photos.RemoveRange(removedPhotoIds.Select(photoId =>
            new ListingPhoto { Id = photoId, ListingId = id, Position = 0, Content = [] }));
        db.Photos.AddRange(newPhotos.Select((content, index) =>
            new ListingPhoto { ListingId = id, Position = nextPosition + index, Content = content }));
        if (!db.ChangeTracker.HasChanges())
            return true;

        db.OutgoingAlerts.AddRange(seekers.Select(seeker => new OutgoingAlert
        {
            MemberId = seeker,
            Kind = AlertKind.ListingChanged,
            SubjectId = id,
            Title = listing.Title,
            ActorId = listing.MemberId,
            CreatedAtUtc = clock.GetUtcNow()
        }));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }

        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    /// <returns>Whether it was saved. It isn't while the item is on loan.</returns>
    public async Task<bool> SetAvailabilityAsync(Guid id, bool isAvailable, CancellationToken cancellationToken) =>
        await db.Listings.Where(listing => listing.Id == id && !listing.IsOnLoan).ExecuteUpdateAsync(
            update => update.SetProperty(listing => listing.IsAvailable, isAvailable), cancellationToken) == 1;

    /// <summary>Deletes the listing and its photos.</summary>
    /// <returns>Whether it is gone. It stays while it is promised to someone.</returns>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Listings.Where(listing => listing.Id == id && listing.PromisedTo == null).ExecuteDeleteAsync(cancellationToken) == 1;

    private IQueryable<Listing> FilterNearbyCandidates(NearbySearchQuery query, BoundingBox bounds, DateOnly today)
    {
        IReadOnlyCollection<Guid> hiddenOwners = query.HiddenOwners;
        bool availableOnly = query.AvailableOnly;
        ListingKind? kind = query.Kind;

        // Prefilter with a conservative bounding box so SQL Server can seek on coordinates before exact Haversine math.
        IQueryable<Listing> source = hiddenOwners.Count == 0
            ? db.Listings
            : db.Listings.Where(listing => !hiddenOwners.Contains(listing.MemberId));

        return source.Where(listing =>
            listing.IsAvailable && !listing.IsHidden &&
            listing.Area.Latitude >= bounds.MinLatitude && listing.Area.Latitude <= bounds.MaxLatitude &&
            listing.Area.Longitude >= bounds.MinLongitude && listing.Area.Longitude <= bounds.MaxLongitude &&
            (listing.PromisedTo == null || (listing.IsOnLoan && !availableOnly)) &&
            (listing.UseBy == null || listing.UseBy >= today) &&
            (kind == null || listing.Kind == kind));
    }

    private static IQueryable<NearbyDistance> WithDistanceKm(IQueryable<Listing> candidates, Area centre)
    {
        double latitude = centre.Latitude, longitude = centre.Longitude, shrink = Math.Cos(centre.Latitude * Radian);
        return candidates.Select(listing => new NearbyDistance
        {
            Listing = listing,
            DistanceKm = EarthDiameterKm * Math.Asin(Math.Sqrt(
                Math.Pow(Math.Sin((listing.Area.Latitude - latitude) * Radian / 2), 2) +
                (shrink * Math.Cos(listing.Area.Latitude * Radian) *
                 Math.Pow(Math.Sin((listing.Area.Longitude - longitude) * Radian / 2), 2))))
        });
    }

    private static IQueryable<NearbyRow> SelectNearbyPage(IQueryable<NearbyDistance> nearby, int radiusKm, int page) =>
        nearby
            .Where(near => near.DistanceKm <= radiusKm)
            .OrderBy(near => near.DistanceKm)
            .ThenByDescending(near => near.Listing.PublishedAtUtc)
            .ThenBy(near => near.Listing.Id)
            .Skip((page - 1) * NearbyPageSize)
            .Take(NearbyPageSize + 1)
            .Select(near => new NearbyRow(
                near.Listing.Id,
                near.Listing.MemberId,
                near.Listing.Kind,
                near.Listing.Title,
                near.Listing.Quantity,
                near.Listing.UseBy,
                near.Listing.Area.Name,
                near.Listing.Photos.OrderBy(photo => photo.Position).Select(photo => photo.Id).First(),
                near.Listing.IsOnLoan,
                near.DistanceKm));

    private static (IReadOnlyList<NearbyListing> Listings, bool HasMore) ToNearbyPage(List<NearbyRow> found) =>
        (
            [
                .. found.Take(NearbyPageSize).Select(near => new NearbyListing(
                    near.Id, near.MemberId, near.Kind, near.Title, near.Quantity, near.UseBy, near.Area, near.PhotoId,
                    near.IsOnLoan, (int)Math.Round(near.DistanceKm)))
            ],
            found.Count > NearbyPageSize);

    private static IQueryable<ListingDetails> Details(IQueryable<Listing> listings) =>
        listings.Select(listing => new ListingDetails(
            listing.Id, listing.MemberId, listing.Kind, listing.Title, listing.Description, listing.Quantity, listing.UseBy,
            listing.Area.Name, listing.IsAvailable && listing.PromisedTo == null, listing.PromisedTo != null, listing.IsOnLoan, listing.PublishedAtUtc,
            listing.Photos.OrderBy(photo => photo.Position).Select(photo => photo.Id).ToList(), listing.IsHidden));

    private sealed class NearbyDistance
    {
        public required Listing Listing { get; init; }
        public required double DistanceKm { get; init; }
    }

    private sealed record NearbyRow(
        Guid Id, Guid MemberId, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string Area, Guid PhotoId,
        bool IsOnLoan, double DistanceKm);
}
