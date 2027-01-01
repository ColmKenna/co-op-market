using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MeetingAttendanceOutcome>))]
internal enum MeetingAttendanceOutcome
{
    Completed = 1,
    NoShow = 2,
    Cancelled = 3
}

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MeetingOverallResult>))]
internal enum MeetingOverallResult
{
    Positive = 1,
    Neutral = 2,
    Negative = 3
}

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProductInterestLevel>))]
internal enum ProductInterestLevel
{
    Low = 1,
    Medium = 2,
    High = 3
}

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OpportunityStage>))]
internal enum OpportunityStage
{
    Prospecting = 1,
    Contacted = 2,
    MeetingScheduled = 3,
    MeetingHeld = 4,
    ProposalSent = 5,
    OrderPlaced = 6,
    ClosedLost = 7
}

/// <summary>Post-meeting outcome and notes scoped strictly to the represented Wholesaler's sales team.</summary>
internal sealed class PostMeetingLog
{
    public const int EditWindowDays = 7;
    public const int ReminderAfterHours = 48;
    public const int NotesMaxLength = 4000;
    public const int ProductsJsonMaxLength = 4000;

    public Guid Id { get; init; }
    public Guid MeetingRequestId { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public Guid RetailerBusinessId { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public MeetingAttendanceOutcome AttendanceOutcome { get; set; }
    public MeetingOverallResult OverallResult { get; set; }
    public string? Notes { get; set; }
    public bool OrderPlaced { get; set; }
    public string? ProductsDiscussedJson { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset ReadOnlyAfterUtc { get; init; }
    public List<PostMeetingLogEdit> Edits { get; } = [];
}

/// <summary>Audit trail entry written whenever a post-meeting log is edited within its 7-day window.</summary>
internal sealed class PostMeetingLogEdit
{
    public const int ChangedFieldsMaxLength = 500;

    public Guid Id { get; init; }
    public Guid PostMeetingLogId { get; init; }
    public Guid EditedByMemberId { get; init; }
    public DateTimeOffset EditedAtUtc { get; init; }
    public required string ChangedFields { get; init; }
    public MeetingAttendanceOutcome PreviousAttendanceOutcome { get; init; }
    public MeetingOverallResult PreviousOverallResult { get; init; }
    public string? PreviousNotes { get; init; }
    public bool PreviousOrderPlaced { get; init; }
}

/// <summary>A tracked sales opportunity for a specific Salesperson, Wholesaler, and Retailer.</summary>
internal sealed class SalesOpportunity
{
    public const int ReasonMaxLength = 500;
    public const int GoneColdDays = 30;

    public Guid Id { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public Guid RetailerBusinessId { get; init; }
    public OpportunityStage Stage { get; set; }
    public string? ClosedLostReason { get; set; }
    public DateTimeOffset LastActivityAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public List<SalesOpportunityTransition> Transitions { get; } = [];
}

/// <summary>Immutable audit record for every opportunity stage creation or transition.</summary>
internal sealed class SalesOpportunityTransition
{
    public Guid Id { get; init; }
    public Guid OpportunityId { get; init; }
    public OpportunityStage? FromStage { get; init; }
    public OpportunityStage ToStage { get; init; }
    public Guid ChangedByMemberId { get; init; }
    public string? Reason { get; init; }
    public bool IsAutomatic { get; init; }
    public DateTimeOffset ChangedAtUtc { get; init; }
}
