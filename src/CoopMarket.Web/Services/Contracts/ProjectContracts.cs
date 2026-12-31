using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <summary>Where a community project stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProjectStatus>))]
public enum ProjectStatus
{
    Open,
    FullySubscribed,
    Closed,
    Cancelled
}

/// <summary>How a member stands with a community project.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CommitmentStatus>))]
public enum CommitmentStatus
{
    Committed,
    Waitlisted,
    Withdrawn,
    Released
}

public sealed record ProjectSummaryDto(
    Guid Id, string Title, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, int RemainingNeed, ProjectStatus Status);

public sealed record MemberProjectsDto(IReadOnlyList<ProjectSummaryDto> Projects, bool HasMore);

public sealed record ProjectInput(
    string? Title, string? Description, string? ProjectDate, string? Place, int? VolunteersNeeded);

public sealed record NearbyProjectDto(
    Guid Id, string Title, DateOnly ProjectDate, string Area, int DistanceKm,
    int VolunteersNeeded, int CommittedCount, int RemainingNeed, ProjectStatus Status,
    string OrganiserName, ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null);

public sealed record NearbyProjectsDto(string Place, IReadOnlyList<NearbyProjectDto> Projects, bool HasMore);

public sealed record ProjectReviewItemDto(
    int Rating, string Comment, string? AuthorName, DateTimeOffset CreatedAtUtc, DateTimeOffset? EditedAtUtc);

public sealed record ProjectReviewTargetDto(
    Guid MemberId, string? MemberName, ProjectReviewItemDto? YourReview, ProjectReviewItemDto? TheirReview);

public sealed record ProjectVolunteerDto(
    Guid MemberId, string DisplayName, CommitmentStatus Status, string? Note,
    DateTimeOffset CommittedAtUtc, ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null);

public sealed record MemberCommitmentDto(
    Guid ProjectId, string Title, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, int RemainingNeed,
    ProjectStatus ProjectStatus, CommitmentStatus CommitmentStatus);

public sealed record ProjectDto(
    Guid Id, string Title, string Description, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, int RemainingNeed, ProjectStatus Status,
    bool IsFullySubscribed, bool HasDatePassed, DateTimeOffset PublishedAtUtc, DateTimeOffset? ClosedAtUtc,
    Guid OrganiserId, string OrganiserName, bool IsYours, int? DistanceKm = null,
    ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null, int VouchCount = 0,
    CommitmentStatus? YourCommitmentStatus = null, bool CanCommit = false, bool CanClose = false,
    bool CanReview = false, IReadOnlyList<ProjectReviewTargetDto>? ReviewTargets = null,
    bool CanCancel = false, IReadOnlyList<ProjectVolunteerDto>? Volunteers = null,
    bool CanJoinWaitlist = false, int WaitlistCount = 0, bool CanWithdraw = false);
