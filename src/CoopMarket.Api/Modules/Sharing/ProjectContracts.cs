using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;

namespace CoopMarket.Api.Modules.Sharing;

internal sealed record CommitProjectRequest(string? Note);

internal sealed record ProjectReviewRequest(int? Rating, string? Comment);

internal sealed record ProjectSummaryResponse(
    Guid Id, string Title, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, int RemainingNeed, ProjectStatus Status);

internal sealed record MemberProjectsResponse(IReadOnlyList<ProjectSummaryResponse> Projects, bool HasMore)
{
    public static MemberProjectsResponse From(IReadOnlyList<ProjectSummary> found, bool hasMore) =>
        new(
            [
                .. found.Select(project => new ProjectSummaryResponse(
                    project.Id, project.Title, project.ProjectDate, project.Area,
                    project.VolunteersNeeded, project.CommittedCount, project.RemainingNeed, project.Status))
            ],
            hasMore);
}

internal sealed record NearbyProjectResponse(
    Guid Id, string Title, DateOnly ProjectDate, string Area, int DistanceKm,
    int VolunteersNeeded, int CommittedCount, int RemainingNeed, ProjectStatus Status,
    string OrganiserName, ReviewSummary? Reviews, VerificationSummary? Verification);

internal sealed record NearbyProjectsResponse(
    string Place, IReadOnlyList<NearbyProjectResponse> Projects, bool HasMore)
{
    public static NearbyProjectsResponse From(
        string place, IReadOnlyList<NearbyProject> found, bool hasMore,
        Dictionary<Guid, string> names, Dictionary<Guid, ReviewSummary> reviews,
        Dictionary<Guid, VerificationSummary> verified) =>
        new(
            place,
            [
                .. found.Where(project => names.ContainsKey(project.OrganiserId)).Select(project => new NearbyProjectResponse(
                    project.Id, project.Title, project.ProjectDate, project.Area, project.DistanceKm,
                    project.VolunteersNeeded, project.CommittedCount, project.RemainingNeed, project.Status,
                    names[project.OrganiserId], reviews.GetValueOrDefault(project.OrganiserId),
                    verified.GetValueOrDefault(project.OrganiserId)))
            ],
            hasMore);
}

internal sealed record ProjectReviewItemResponse(
    int Rating, string Comment, string? AuthorName, DateTimeOffset CreatedAtUtc, DateTimeOffset? EditedAtUtc)
{
    public static ProjectReviewItemResponse From(ProjectReview review, string? authorName) =>
        new(review.Rating, review.Comment, authorName, review.CreatedAtUtc, review.EditedAtUtc);
}

internal sealed record ProjectReviewTargetResponse(
    Guid MemberId, string? MemberName, ProjectReviewItemResponse? YourReview, ProjectReviewItemResponse? TheirReview);

internal sealed record ProjectVolunteerResponse(
    Guid MemberId, string DisplayName, CommitmentStatus Status, string? Note,
    DateTimeOffset CommittedAtUtc, ReviewSummary? Reviews, VerificationSummary? Verification);

internal sealed record MemberCommitmentResponse(
    Guid ProjectId, string Title, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, int RemainingNeed,
    ProjectStatus ProjectStatus, CommitmentStatus CommitmentStatus)
{
    public static MemberCommitmentResponse From(MemberCommitmentSummary summary) =>
        new(
            summary.ProjectId, summary.Title, summary.ProjectDate, summary.Area,
            summary.VolunteersNeeded, summary.CommittedCount,
            Math.Max(0, summary.VolunteersNeeded - summary.CommittedCount),
            summary.ProjectStatus, summary.CommitmentStatus);
}

internal sealed record ProjectResponse(
    Guid Id, string Title, string Description, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, int RemainingNeed, ProjectStatus Status,
    bool IsFullySubscribed, bool HasDatePassed, DateTimeOffset PublishedAtUtc, DateTimeOffset? ClosedAtUtc,
    Guid OrganiserId, string OrganiserName, bool IsYours, int? DistanceKm,
    ReviewSummary? Reviews, VerificationSummary? Verification, int VouchCount,
    CommitmentStatus? YourCommitmentStatus, bool CanCommit, bool CanJoinWaitlist, bool CanWithdraw,
    int WaitlistCount, bool CanClose, bool CanCancel, bool CanReview,
    IReadOnlyList<ProjectReviewTargetResponse> ReviewTargets,
    IReadOnlyList<ProjectVolunteerResponse> Volunteers)
{
    public static ProjectResponse From(
        ProjectDetails project, MemberSummary organiser, MemberSummary? viewer, DateOnly today,
        bool isBlocked, Dictionary<Guid, ReviewSummary> reviews, Dictionary<Guid, VerificationSummary> verified,
        int vouchCount, CommitmentStatus? yourCommitmentStatus, bool isParticipant, int waitlistCount,
        IReadOnlyList<ProjectReviewTargetResponse> reviewTargets,
        IReadOnlyList<ProjectVolunteerResponse> volunteers)
    {
        bool isYours = viewer?.Id == organiser.Id;
        bool hasDatePassed = project.ProjectDate < today;
        bool isFullySubscribed = project.IsFullySubscribed;
        bool canCommit = viewer is { IsSuspended: false } && !isYours && !isBlocked &&
                         !hasDatePassed && project.Status == ProjectStatus.Open &&
                         !isFullySubscribed && yourCommitmentStatus != CommitmentStatus.Committed;
        bool canJoinWaitlist = viewer is { IsSuspended: false } && !isYours && !isBlocked &&
                               !hasDatePassed && isFullySubscribed &&
                               project.Status is ProjectStatus.Open or ProjectStatus.FullySubscribed &&
                               yourCommitmentStatus is not (CommitmentStatus.Committed or CommitmentStatus.Waitlisted);
        bool canWithdraw = viewer is { IsSuspended: false } && !isYours && !hasDatePassed &&
                           project.Status is ProjectStatus.Open or ProjectStatus.FullySubscribed &&
                           yourCommitmentStatus is CommitmentStatus.Committed or CommitmentStatus.Waitlisted;
        bool canClose = isYours && project.CanClose(today);
        bool canCancel = isYours && project.Status is ProjectStatus.Open or ProjectStatus.FullySubscribed;
        bool canReview = project.Status == ProjectStatus.Closed && isParticipant;

        return new ProjectResponse(
            project.Id, project.Title, project.Description, project.ProjectDate, project.Area,
            project.VolunteersNeeded, project.CommittedCount, project.RemainingNeed, project.Status,
            isFullySubscribed, hasDatePassed, project.PublishedAtUtc, project.ClosedAtUtc,
            organiser.Id, organiser.DisplayName, isYours, organiser.DistanceKmFrom(viewer),
            reviews.GetValueOrDefault(organiser.Id), verified.GetValueOrDefault(organiser.Id), vouchCount,
            yourCommitmentStatus, canCommit, canJoinWaitlist, canWithdraw, waitlistCount,
            canClose, canCancel, canReview, reviewTargets, volunteers);
    }
}
