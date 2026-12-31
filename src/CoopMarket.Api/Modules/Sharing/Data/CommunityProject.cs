using System.Text.Json.Serialization;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Sharing.Data;

/// <summary>Where a community project stands. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProjectStatus>))]
public enum ProjectStatus
{
    /// <summary>Accepting new volunteer commitments.</summary>
    Open = 0,

    /// <summary>Enough volunteers have committed; no more active commitments are accepted.</summary>
    FullySubscribed = 1,

    /// <summary>The project date passed and the organiser closed it, unlocking reviews.</summary>
    Closed = 2,

    /// <summary>The organiser cancelled the project (or left before it took place).</summary>
    Cancelled = 3
}

/// <summary>How a member stands with a community project. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CommitmentStatus>))]
public enum CommitmentStatus
{
    /// <summary>Actively committed to help.</summary>
    Committed = 0,

    /// <summary>On the waiting list (for US-040).</summary>
    Waitlisted = 1,

    /// <summary>Withdrawn by the volunteer before the project date (for US-041).</summary>
    Withdrawn = 2,

    /// <summary>Released when the project was cancelled or the member departed (for US-039).</summary>
    Released = 3
}

/// <summary>A local collective effort organised by a member.</summary>
internal sealed class CommunityProject
{
    public const int TitleMaxLength = 100;
    public const int DescriptionMaxLength = 2000;
    public const int MinVolunteersNeeded = 1;
    public const int MaxVolunteersNeeded = 500;

    /// <summary>Chosen by the caller, so that sending the same project twice makes one.</summary>
    public required Guid Id { get; init; }

    public required Guid OrganiserId { get; init; }
    public required string Title { get; set; }
    public required string Description { get; set; }

    /// <summary>The day the project takes place, in Ireland.</summary>
    public required DateOnly ProjectDate { get; set; }

    /// <summary>Roughly where the project takes place.</summary>
    public required Area Area { get; set; }

    public required int VolunteersNeeded { get; set; }
    public int CommittedCount { get; set; }
    public ProjectStatus Status { get; set; } = ProjectStatus.Open;

    /// <summary>Whether its organiser is suspended or paused, so that nobody else sees it.</summary>
    public bool IsHidden { get; init; }

    public required DateTimeOffset PublishedAtUtc { get; init; }
    public DateTimeOffset? ClosedAtUtc { get; set; }

    public byte[] Version { get; init; } = [];

    public List<VolunteerCommitment> Commitments { get; init; } = [];
    public List<ProjectReview> Reviews { get; init; } = [];

    public int RemainingNeed => Math.Max(0, VolunteersNeeded - CommittedCount);

    public bool IsFullySubscribed =>
        Status == ProjectStatus.FullySubscribed ||
        (Status == ProjectStatus.Open && CommittedCount >= VolunteersNeeded);

    public bool CanClose(DateOnly today) =>
        Status is ProjectStatus.Open or ProjectStatus.FullySubscribed && ProjectDate < today;

    public bool CanReview => Status == ProjectStatus.Closed;
}

/// <summary>A member's commitment to help with a community project.</summary>
internal sealed class VolunteerCommitment
{
    public const int NoteMaxLength = 500;

    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid ProjectId { get; init; }
    public required Guid MemberId { get; init; }
    public CommitmentStatus Status { get; set; } = CommitmentStatus.Committed;
    public string? Note { get; set; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>An attributed review between a project's organiser and a committed volunteer after it closes.</summary>
internal sealed class ProjectReview
{
    public const int CommentMaxLength = 1000;
    public const int BestRating = 5;

    public required Guid ProjectId { get; init; }
    public required Guid AuthorId { get; init; }
    public required Guid SubjectId { get; init; }
    public required int Rating { get; set; }
    public required string Comment { get; set; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? EditedAtUtc { get; set; }
}
