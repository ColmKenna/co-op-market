using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <param name="DistanceKm">Roughly how far away they are, or null when that isn't known.</param>
/// <param name="IsSuspended">Whether an administrator suspended them. Only they and the staff still see the profile.</param>
/// <param name="CanSuspend">Whether the member who asks may suspend or reinstate them.</param>
public sealed record MemberDto(Guid Id, string DisplayName, DateTimeOffset JoinedAtUtc, string? Area, bool IsYou,
    int? DistanceKm = null, VerificationSummaryDto? Verification = null, bool IsVerificationPending = false,
    bool IsSuspended = false, bool CanSuspend = false, VouchesDto? Vouches = null, bool IsBlockedByYou = false,
    bool IsCommunityChampion = false, bool CanManageChampion = false);

/// <summary>Someone whom the member blocked.</summary>
public sealed record BlockDto(Guid MemberId, string MemberName, DateTimeOffset CreatedAtUtc);

/// <summary>What the viewer may do about vouching for someone.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VouchState>))]
public enum VouchState
{
    None,

    /// <summary>They have to get verified first.</summary>
    NeedsVerification,

    Possible,
    Given
}

public sealed record VouchDto(
    Guid AuthorId, string AuthorName, DateTimeOffset CreatedAtUtc,
    bool IsChampion = false, bool IsWithdrawn = false);

/// <param name="Count">How many members vouch.</param>
/// <param name="Shown">The first of them. The viewer comes before the others.</param>
public sealed record VouchesDto(int Count, IReadOnlyList<VouchDto> Shown, VouchState Yours);

/// <summary>How a member was reviewed.</summary>
/// <param name="Average">Out of 5, to one decimal.</param>
public sealed record ReviewSummaryDto(int Count, double Average);

/// <param name="Rating">From 1 to 5.</param>
/// <param name="AuthorName">Who wrote it, or null when they left.</param>
public sealed record ReviewDto(
    int Rating, string Comment, string? AuthorName, DateTimeOffset CreatedAtUtc, DateTimeOffset? EditedAtUtc);

/// <param name="Summary">Of every review, or null when there are none.</param>
/// <param name="Reviews">One page, newest first.</param>
/// <param name="Disputes">The claims that moderators decided against the member lately, or null.</param>
public sealed record ReviewsDto(
    ReviewSummaryDto? Summary, IReadOnlyList<ReviewDto> Reviews, bool HasMore, DisputeSummaryDto? Disputes = null);

/// <param name="LatestAtUtc">When the last one was decided.</param>
public sealed record DisputeSummaryDto(int Count, DateTimeOffset LatestAtUtc);

/// <param name="Show">Whether to ask the member for their location. The API says yes only once.</param>
public sealed record AreaPromptDto(bool Show);

public sealed record AccountDto(IReadOnlyList<string> Roles)
{
    public bool IsAdministrator => Roles.Contains("SysAdmin");
    public bool CanModerate => IsAdministrator || Roles.Contains("Moderator");
}
