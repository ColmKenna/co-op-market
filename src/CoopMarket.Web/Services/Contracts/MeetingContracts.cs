using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

[JsonConverter(typeof(JsonStringEnumConverter<MeetingStatus>))]
public enum MeetingStatus
{
    Pending,
    Confirmed,
    Declined,
    Rescheduling,
    Cancelled,
    Expired,
    AwaitingLog,
    Completed
}

[JsonConverter(typeof(JsonStringEnumConverter<MeetingLocationType>))]
public enum MeetingLocationType
{
    InPerson,
    Virtual
}

public sealed record MeetingRetailerDto(Guid BusinessId, string Name, string Place);
public sealed record MeetingRetailerPageDto(MeetingRetailerDto[] Items);

public sealed record MeetingWholesalerOptionDto(Guid BusinessId, string Name, string Place);

public sealed record MeetingProductOptionDto(
    Guid Id, string Name, Guid? ImageId, decimal? RetailerUnitPrice, bool IsAvailable);
public sealed record MeetingProductOptionPageDto(MeetingProductOptionDto[] Items);

public sealed record MeetingProductRefDto(
    Guid ProductId, string Name, Guid? ImageId, decimal? RetailerUnitPrice, bool IsAvailable);

[JsonConverter(typeof(JsonStringEnumConverter<CalendarEntryKind>))]
public enum CalendarEntryKind
{
    BlockedTime,
    FollowUpTask
}

public sealed record MeetingConflictDto(
    Guid Id, string WholesalerName, string RetailerName, DateTimeOffset StartUtc, int DurationMinutes);

public sealed record MeetingSummaryDto(
    Guid Id,
    Guid SalespersonMemberId,
    string SalespersonName,
    Guid WholesalerBusinessId,
    string WholesalerName,
    Guid RetailerBusinessId,
    string RetailerName,
    string RetailerPlace,
    DateTimeOffset ProposedStartUtc,
    int DurationMinutes,
    MeetingLocationType LocationType,
    string Agenda,
    MeetingStatus Status,
    int RescheduleRoundCount,
    bool ProposedByOther,
    string? CancelReason,
    string? DeclineReason,
    DateTimeOffset CreatedAtUtc,
    MeetingProductRefDto[] ProductReferences,
    string Region = "",
    int RetailerColorIndex = 0,
    bool HasScheduleConflict = false,
    MeetingConflictDto[]? ConflictingMeetings = null);

public sealed record CalendarEntryDto(
    Guid Id,
    CalendarEntryKind Kind,
    string Title,
    string? Notes,
    DateTimeOffset StartUtc,
    int DurationMinutes,
    Guid? WholesalerBusinessId,
    string? WholesalerName,
    Guid? RelatedMeetingId,
    string? Region,
    bool IsCompleted);

public sealed record TerritoryGroupDto(
    string Region,
    DateOnly WeekStart,
    int MeetingCount,
    Guid[] MeetingIds);

public sealed record CalendarMeetingItemDto(
    Guid Id,
    Guid WholesalerBusinessId,
    string WholesalerName,
    Guid RetailerBusinessId,
    string RetailerName,
    string RetailerPlace,
    string Region,
    int RetailerColorIndex,
    DateTimeOffset ProposedStartUtc,
    int DurationMinutes,
    MeetingLocationType LocationType,
    string Agenda,
    MeetingStatus Status,
    bool ProposedByOther,
    bool HasScheduleConflict,
    bool IsTerritoryGroup,
    DateOnly Day);

public sealed record SalespersonCalendarDto(
    string View,
    DateOnly AnchorDate,
    DateOnly StartDate,
    DateOnly EndDate,
    string? RegionFilter,
    string[] AvailableRegions,
    CalendarMeetingItemDto[] Meetings,
    CalendarEntryDto[] Entries,
    TerritoryGroupDto[] TerritoryGroups);

public sealed record CreateBlockedTimeInput(
    string Title,
    DateTimeOffset StartUtc,
    int DurationMinutes,
    string? Notes = null);

public sealed record MeetingsViewDto(
    MeetingSummaryDto[] Items,
    bool HasActiveAffiliation,
    MeetingWholesalerOptionDto[] AffiliatedWholesalers);

public sealed record SendMeetingRequestInput(
    Guid WholesalerBusinessId,
    Guid RetailerBusinessId,
    DateTimeOffset ProposedStartUtc,
    int DurationMinutes,
    string LocationType,
    string Agenda,
    Guid[] ProductIds,
    bool ConfirmConflict = false);

public sealed record CancelMeetingInput(string? Reason = null);

public sealed record AcceptMeetingInput(bool ConfirmConflict = false);

public sealed record DeclineMeetingInput(string? Reason = null);

public sealed record RescheduleMeetingInput(DateTimeOffset ProposedStartUtc, int? DurationMinutes = null, string? Note = null);

[JsonConverter(typeof(JsonStringEnumConverter<MeetingAttendanceOutcome>))]
public enum MeetingAttendanceOutcome
{
    Completed,
    NoShow,
    Cancelled
}

[JsonConverter(typeof(JsonStringEnumConverter<MeetingOverallResult>))]
public enum MeetingOverallResult
{
    Positive,
    Neutral,
    Negative
}

public sealed record DiscussedProductDto(Guid ProductId, string Name, string InterestLevel);

public sealed record FollowUpTaskInput(string Title, DateTimeOffset DueAtUtc, int DurationMinutes = 30, string? Notes = null);

public sealed record SavePostMeetingLogInput(
    string AttendanceOutcome,
    string OverallResult,
    string? Notes,
    bool OrderPlaced = false,
    DiscussedProductDto[]? ProductsDiscussed = null,
    FollowUpTaskInput[]? FollowUpTasks = null);

public sealed record PostMeetingLogEditDto(
    Guid Id, DateTimeOffset EditedAtUtc, string ChangedFields,
    MeetingAttendanceOutcome PreviousAttendanceOutcome, MeetingOverallResult PreviousOverallResult,
    string? PreviousNotes, bool PreviousOrderPlaced);

public sealed record PostMeetingLogDto(
    Guid Id, MeetingAttendanceOutcome AttendanceOutcome, MeetingOverallResult OverallResult,
    string? Notes, bool OrderPlaced, DiscussedProductDto[] ProductsDiscussed,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, DateTimeOffset ReadOnlyAfterUtc,
    PostMeetingLogEditDto[] Edits);

public sealed record MeetingLogViewDto(
    Guid MeetingId, string WholesalerName, string RetailerName, DateTimeOffset ProposedStartUtc,
    int DurationMinutes, MeetingStatus Status, bool CanEdit, DateTimeOffset? ReadOnlyAfterUtc,
    bool PromptReschedule, PostMeetingLogDto? Log, MeetingProductOptionDto[] WholesalerProducts);

public sealed record BriefingRetailerProfileDto(
    string Name, string Place, string AddressLine1, string? AddressLine2,
    string? Postcode, string ContactEmail, string? Phone, DateTimeOffset JoinedAtUtc);

public sealed record BriefingOrderDto(
    Guid OrderId, long OrderNumber, DateTimeOffset PlacedAtUtc, string Status,
    decimal Total, int ItemCount, string[] ProductNames);

public sealed record BriefingTeamLogDto(
    Guid Id, string AuthorFirstName, string AuthorRole,
    MeetingAttendanceOutcome AttendanceOutcome, MeetingOverallResult OverallResult,
    string? Notes, bool OrderPlaced, DateTimeOffset CreatedAtUtc);

public sealed record BriefingOpportunityDto(
    Guid Id, string Stage, DateTimeOffset LastActivityAtUtc);

public sealed record MeetingBriefingDto(
    Guid MeetingId, string WholesalerName, DateTimeOffset ProposedStartUtc, int DurationMinutes,
    MeetingLocationType LocationType, string Agenda, MeetingStatus Status,
    BriefingRetailerProfileDto RetailerProfile,
    BriefingOrderDto[] PurchaseHistory,
    BriefingTeamLogDto[] TeamLogs,
    BriefingOpportunityDto[] OpenOpportunities,
    MeetingProductRefDto[] ProductReferences,
    bool IsNewProspect,
    string? PrivatePrepNotes);

public sealed record SavePrivateNotesInput(string? Notes);

public sealed record SendProductOutreachInput(
    Guid WholesalerBusinessId,
    Guid RetailerBusinessId,
    Guid ProductId,
    string? Note = null);

public sealed record ProductOutreachDto(
    Guid Id,
    Guid WholesalerBusinessId,
    string WholesalerName,
    Guid RetailerBusinessId,
    string RetailerName,
    Guid SalespersonMemberId,
    string SalespersonName,
    Guid ProductId,
    string ProductName,
    Guid? ImageId,
    decimal? RetailerUnitPrice,
    bool IsAvailable,
    string? Note,
    DateTimeOffset SentAtUtc);

public sealed record ProductOutreachPageDto(ProductOutreachDto[] Items);
