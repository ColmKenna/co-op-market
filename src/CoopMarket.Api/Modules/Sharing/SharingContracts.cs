using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Api.Modules.Sharing;

internal sealed record SetAvailabilityRequest(bool IsAvailable);

/// <summary>What a member types about a listing, whether it is new or not.</summary>
internal sealed record ListingForm(
    [FromForm] string? Title, [FromForm] string? Description, [FromForm] string? Quantity, [FromForm] string? UseBy,
    [FromForm] string? AvailabilityDescription, [FromForm] string? Place, IFormFileCollection Photos);

internal sealed record CheckedForm(
    string Title, string Description, string? Quantity, DateOnly? UseBy, string? AvailabilityDescription,
    Area Area, IReadOnlyList<byte[]> Photos)
{
    public Listing ToListing(Guid id, Guid memberId, ListingKind kind, DateTimeOffset publishedAtUtc) =>
        new()
        {
            Id = id,
            MemberId = memberId,
            Kind = kind,
            Title = Title,
            Description = Description,
            Quantity = Quantity,
            UseBy = UseBy,
            AvailabilityDescription = AvailabilityDescription,
            Area = Area,
            PublishedAtUtc = publishedAtUtc,
            Photos = [.. Photos.Select((content, index) => new ListingPhoto { Position = index, Content = content })]
        };

    public void ApplyTo(Listing edited)
    {
        edited.Title = Title;
        edited.Description = Description;
        edited.Quantity = Quantity;
        edited.UseBy = UseBy;
        edited.AvailabilityDescription = AvailabilityDescription;
        edited.Area = Area;
    }
}

internal sealed record ListingSummaryResponse(
    Guid Id, ListingKind Kind, string Title, string Area, bool IsAvailable, bool IsOnLoan, bool HasExpired, Guid? PhotoId);

internal sealed record MemberListingsResponse(IReadOnlyList<ListingSummaryResponse> Listings, bool HasMore)
{
    public static MemberListingsResponse From(
        IReadOnlyList<ListingSummary> found, bool hasMore, bool isBlocked, DateOnly today) =>
        new(
            [
                .. found.Select(listing => new ListingSummaryResponse(
                    listing.Id, listing.Kind, listing.Title, listing.Area, listing.IsAvailable && !isBlocked, listing.IsOnLoan,
                    listing.UseBy < today, listing.PhotoId))
            ],
            hasMore);
}

internal sealed record NearbyListingResponse(
    Guid Id, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string? AvailabilityDescription,
    string Area, int DistanceKm, Guid? PhotoId, bool IsOnLoan, string MemberName,
    ReviewSummary? Reviews, VerificationSummary? Verification);

internal sealed record NearbyResponse(string Place, IReadOnlyList<NearbyListingResponse> Listings, bool HasMore)
{
    public static NearbyResponse From(
        string place, IReadOnlyList<NearbyListing> found, bool hasMore, Dictionary<Guid, string> names,
        Dictionary<Guid, ReviewSummary> reviews, Dictionary<Guid, VerificationSummary> verified) =>
        new(
            place,
            [
                .. found.Where(listing => names.ContainsKey(listing.MemberId)).Select(listing => new NearbyListingResponse(
                    listing.Id, listing.Kind, listing.Title, listing.Quantity, listing.UseBy, listing.AvailabilityDescription,
                    listing.Area, listing.DistanceKm, listing.PhotoId, listing.IsOnLoan, names[listing.MemberId],
                    reviews.GetValueOrDefault(listing.MemberId), verified.GetValueOrDefault(listing.MemberId)))
            ],
            hasMore);
}

/// <param name="IsPromised">Whether two members agreed on it, so that nobody else can ask for it.</param>
/// <param name="IsOnLoan">Whether it also changed hands.</param>
/// <param name="DistanceKm">Roughly how far its owner is from whoever asked, or null when that isn't known.</param>
/// <param name="Reviews">How its owner was reviewed, or null when nobody has.</param>
/// <param name="Verification">What was checked about its owner, or null.</param>
/// <param name="VouchCount">How many members vouch for its owner.</param>
internal sealed record ListingInterestResponse(
    Guid ListingId, string Title, string Area, bool IsOnLoan, bool IsAvailable, DateTimeOffset CreatedAtUtc)
{
    public static ListingInterestResponse From(ListingInterestSummary interest) =>
        new(interest.ListingId, interest.Title, interest.Area, interest.IsOnLoan, interest.IsAvailable, interest.CreatedAtUtc);
}

internal sealed record ListingResponse(
    Guid Id, ListingKind Kind, string Title, string Description, string? Quantity, DateOnly? UseBy,
    string? AvailabilityDescription, string Area, bool IsAvailable, bool IsPromised, bool IsOnLoan, bool HasExpired,
    DateTimeOffset PublishedAtUtc, IReadOnlyList<Guid> PhotoIds, Guid MemberId, string MemberName, bool IsYours,
    int? DistanceKm, ReviewSummary? Reviews, VerificationSummary? Verification, int VouchCount,
    bool HasRegisteredInterest = false)
{
    public static ListingResponse From(
        ListingDetails listing, MemberSummary member, MemberSummary? viewer, DateOnly today, bool isBlocked,
        Dictionary<Guid, ReviewSummary> reviews, Dictionary<Guid, VerificationSummary> verified, int vouchCount,
        bool hasRegisteredInterest = false)
    {
        bool isYours = viewer?.Id == member.Id;
        bool isAvailable = listing.IsAvailable && !isBlocked;
        return new ListingResponse(
            listing.Id, listing.Kind, listing.Title, listing.Description, listing.Quantity, listing.UseBy,
            isAvailable || isYours ? listing.AvailabilityDescription : null, listing.Area, isAvailable,
            listing.IsPromised, listing.IsOnLoan, listing.UseBy < today, listing.PublishedAtUtc,
            listing.PhotoIds, member.Id, member.DisplayName, isYours, member.DistanceKmFrom(viewer),
            reviews.GetValueOrDefault(member.Id), verified.GetValueOrDefault(member.Id), vouchCount,
            hasRegisteredInterest);
    }
}
