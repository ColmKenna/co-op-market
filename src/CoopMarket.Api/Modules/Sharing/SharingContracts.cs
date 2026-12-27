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
    [FromForm] string? Place, IFormFileCollection Photos);

internal sealed record CheckedForm(
    string Title, string Description, string? Quantity, DateOnly? UseBy, Area Area, IReadOnlyList<byte[]> Photos);

internal sealed record ListingSummaryResponse(
    Guid Id, ListingKind Kind, string Title, string Area, bool IsAvailable, bool IsOnLoan, bool HasExpired, Guid PhotoId);

internal sealed record MemberListingsResponse(IReadOnlyList<ListingSummaryResponse> Listings, bool HasMore);

internal sealed record NearbyListingResponse(
    Guid Id, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string Area, int DistanceKm, Guid PhotoId,
    bool IsOnLoan, string MemberName, ReviewSummary? Reviews, VerificationSummary? Verification);

internal sealed record NearbyResponse(string Place, IReadOnlyList<NearbyListingResponse> Listings, bool HasMore);

/// <param name="IsPromised">Whether two members agreed on it, so that nobody else can ask for it.</param>
/// <param name="IsOnLoan">Whether it also changed hands.</param>
/// <param name="DistanceKm">Roughly how far its owner is from whoever asked, or null when that isn't known.</param>
/// <param name="Reviews">How its owner was reviewed, or null when nobody has.</param>
/// <param name="Verification">What was checked about its owner, or null.</param>
/// <param name="VouchCount">How many members vouch for its owner.</param>
internal sealed record ListingResponse(
    Guid Id, ListingKind Kind, string Title, string Description, string? Quantity, DateOnly? UseBy, string Area,
    bool IsAvailable, bool IsPromised, bool IsOnLoan, bool HasExpired, DateTimeOffset PublishedAtUtc, IReadOnlyList<Guid> PhotoIds,
    Guid MemberId, string MemberName, bool IsYours, int? DistanceKm, ReviewSummary? Reviews,
    VerificationSummary? Verification, int VouchCount);
