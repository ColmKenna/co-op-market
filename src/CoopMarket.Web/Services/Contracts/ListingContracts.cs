using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <summary>What a member offers locally.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ListingKind>))]
public enum ListingKind
{
    Item,
    Produce,
    TimeOrSkills
}

/// <param name="HasExpired">Whether it is produce past its date, which people can no longer find.</param>
/// <param name="IsOnLoan">Whether someone has it. It isn't available then.</param>
public sealed record ListingSummaryDto(
    Guid Id, ListingKind Kind, string Title, string Area, bool IsAvailable, bool HasExpired, Guid? PhotoId,
    bool IsOnLoan = false);

/// <param name="Listings">One page, newest first.</param>
/// <param name="HasMore">Whether another page follows.</param>
public sealed record MemberListingsDto(IReadOnlyList<ListingSummaryDto> Listings, bool HasMore);

/// <summary>What a member typed about a listing.</summary>
public sealed record ListingInput(
    string? Title, string? Description, string? Quantity, string? UseBy, string? Place, IReadOnlyList<IFormFile> Photos,
    IReadOnlyList<Guid> KeepPhotos, string? AvailabilityDescription = null);

public sealed record NearbyListingDto(
    Guid Id, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string Area, int DistanceKm, Guid? PhotoId,
    string MemberName, bool IsOnLoan = false, ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null,
    string? AvailabilityDescription = null);

/// <param name="Place">The place's full name, however it was typed.</param>
/// <param name="Listings">One page, nearest first.</param>
/// <param name="HasMore">Whether another page follows.</param>
public sealed record NearbyDto(string Place, IReadOnlyList<NearbyListingDto> Listings, bool HasMore);

public sealed record ListingInterestDto(
    Guid ListingId, string Title, string Area, bool IsOnLoan, bool IsAvailable, DateTimeOffset CreatedAtUtc);

public sealed record ListingDto(
    Guid Id, ListingKind Kind, string Title, string Description, string? Quantity, DateOnly? UseBy, string Area,
    bool IsAvailable, bool HasExpired, DateTimeOffset PublishedAtUtc, IReadOnlyList<Guid> PhotoIds, Guid MemberId, string MemberName, bool IsYours,
    int? DistanceKm = null, bool IsPromised = false, bool IsOnLoan = false,
    ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null, int VouchCount = 0,
    string? AvailabilityDescription = null, bool HasRegisteredInterest = false);
