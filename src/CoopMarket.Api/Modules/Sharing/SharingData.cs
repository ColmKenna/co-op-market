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

        List<CommunityProject> projects = await db.Projects.AsNoTracking()
            .Where(project => project.OrganiserId == member.Id)
            .OrderBy(project => project.PublishedAtUtc)
            .ToListAsync(cancellationToken);
        List<VolunteerCommitment> commitments = await db.VolunteerCommitments.AsNoTracking()
            .Where(commitment => commitment.MemberId == member.Id)
            .OrderBy(commitment => commitment.CreatedAtUtc)
            .ToListAsync(cancellationToken);
        List<ProjectReview> reviews = await db.ProjectReviews.AsNoTracking()
            .Where(review => review.AuthorId == member.Id || review.SubjectId == member.Id)
            .OrderBy(review => review.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        List<ListingInterest> interests = await db.Interests.AsNoTracking()
            .Where(interest => interest.MemberId == member.Id)
            .OrderBy(interest => interest.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        Guid[] relatedProjectIds =
        [
            .. commitments.Select(commitment => commitment.ProjectId)
                .Concat(reviews.Select(review => review.ProjectId))
                .Except(projects.Select(project => project.Id))
                .Distinct()
        ];
        Guid[] relatedListingIds =
        [
            .. interests.Select(interest => interest.ListingId)
                .Except(listings.Select(listing => listing.Id))
                .Distinct()
        ];
        Dictionary<Guid, string> listingTitles = listings.ToDictionary(listing => listing.Id, listing => listing.Title);
        if (relatedListingIds.Length > 0)
        {
            var extraListings = await db.Listings.AsNoTracking()
                .Where(listing => relatedListingIds.Contains(listing.Id))
                .Select(listing => new { listing.Id, listing.Title })
                .ToListAsync(cancellationToken);
            foreach (var extra in extraListings)
                listingTitles[extra.Id] = extra.Title;
        }
        Dictionary<Guid, string> titles = projects.ToDictionary(project => project.Id, project => project.Title);
        if (relatedProjectIds.Length > 0)
        {
            var extraTitles = await db.Projects.AsNoTracking()
                .Where(project => relatedProjectIds.Contains(project.Id))
                .Select(project => new { project.Id, project.Title })
                .ToListAsync(cancellationToken);
            foreach (var extra in extraTitles)
                titles[extra.Id] = extra.Title;
        }

        Guid[] memberIds =
        [
            .. reviews.Select(review => review.AuthorId)
                .Concat(reviews.Select(review => review.SubjectId))
                .Where(id => id != member.Id)
                .Distinct()
        ];

        return new PendingExportSections(memberIds, names =>
        [
            new ExportSection("listings", "Your listings", listings.Select(listing => new
            {
                listing.Title, listing.Kind, listing.Description, listing.Quantity, listing.UseBy,
                listing.AvailabilityDescription, TownOrVillage = listing.Area.Name,
                listing.IsAvailable, listing.IsOnLoan, PublishedAt = listing.PublishedAtUtc,
                Photos = photos[listing.Id].Select(id => new ExportPhoto(id, token => ReadAsync(id, token))).ToArray()
            }).ToArray()),
            new ExportSection("projects", "Community projects you organised", projects.Select(project => new
            {
                project.Title, project.Description, project.ProjectDate, TownOrVillage = project.Area.Name,
                project.VolunteersNeeded, project.CommittedCount, project.Status,
                PublishedAt = project.PublishedAtUtc, ClosedAt = project.ClosedAtUtc
            }).ToArray()),
            new ExportSection("volunteerCommitments", "Your volunteer commitments", commitments.Select(commitment => new
            {
                Project = titles.GetValueOrDefault(commitment.ProjectId, ""),
                commitment.Status, commitment.Note,
                CommittedAt = commitment.CreatedAtUtc, UpdatedAt = commitment.UpdatedAtUtc
            }).ToArray()),
            new ExportSection("projectReviewsWritten", "Project reviews you wrote", DescribeReviews(review => review.AuthorId == member.Id, names)),
            new ExportSection("projectReviewsReceived", "Project reviews about you", DescribeReviews(review => review.SubjectId == member.Id, names)),
            new ExportSection("listingInterests", "On-loan items you're watching", interests.Select(interest => new
            {
                Listing = listingTitles.GetValueOrDefault(interest.ListingId, ""),
                RegisteredAt = interest.CreatedAtUtc
            }).ToArray())
        ]);

        object[] DescribeReviews(Func<ProjectReview, bool> which, ExportedNames names) =>
        [
            .. reviews.Where(which).Select(review => new
            {
                By = names[review.AuthorId],
                About = names[review.SubjectId],
                Project = titles.GetValueOrDefault(review.ProjectId, ""),
                Stars = review.Rating,
                review.Comment,
                WrittenAt = review.CreatedAtUtc,
                ChangedAt = review.EditedAtUtc
            })
        ];
    }

    private Task<byte[]?> ReadAsync(Guid photoId, CancellationToken cancellationToken) =>
        db.Photos.Where(photo => photo.Id == photoId).Select(photo => photo.Content).SingleOrDefaultAsync(cancellationToken);
}
