using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Sharing;

internal sealed class SharingData(SharingDbContext db) : IMemberDataSource
{
    public async Task<PendingExportSections> CollectAsync(ExportedMember member, CancellationToken cancellationToken)
    {
        List<Listing> listings = await db.Listings.AsNoTracking().Where(listing => listing.MemberId == member.Id)
            .OrderBy(listing => listing.PublishedAtUtc).ToListAsync(cancellationToken);
        ILookup<Guid, Guid> photos = listings.Count == 0
            ? Enumerable.Empty<Guid>().ToLookup(id => id)
            : (await db.Photos.Where(photo => db.Listings.Any(
                    listing => listing.Id == photo.ListingId && listing.MemberId == member.Id))
                .OrderBy(photo => photo.Position)
                .Select(photo => new { photo.ListingId, photo.Id }).ToListAsync(cancellationToken))
            .ToLookup(photo => photo.ListingId, photo => photo.Id);

        return PendingExportSections.Ready(
        [
            new ExportSection("listings", "Your listings", listings.Select(listing => new
            {
                listing.Title, listing.Kind, listing.Description, listing.Quantity, listing.UseBy,
                listing.AvailabilityDescription, TownOrVillage = listing.Area.Name,
                listing.IsAvailable, listing.IsOnLoan, PublishedAt = listing.PublishedAtUtc,
                Photos = photos[listing.Id].Select(id => new ExportPhoto(id, token => ReadAsync(id, token))).ToArray()
            }).ToArray())
        ]);
    }

    private Task<byte[]?> ReadAsync(Guid photoId, CancellationToken cancellationToken) =>
        db.Photos.Where(photo => photo.Id == photoId).Select(photo => photo.Content).SingleOrDefaultAsync(cancellationToken);
}
