using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

public sealed record SalesReportStageCountDto(OpportunityStage Stage, int Count);
public sealed record SalesReportProductCountDto(string ProductName, int MentionCount);
public sealed record SalesReportLostReasonDto(string Reason, int Count);
public sealed record SalesReportAttentionItemDto(
    Guid SalespersonMemberId, string SalespersonName, int MissingLogCount, DateTimeOffset OldestUnloggedAtUtc);
public sealed record SalesReportTerritoryCoverageDto(
    string County, int MeetingCount, int OpportunityCount, bool HasZeroActivity);
public sealed record SalesReportPersonRowDto(
    Guid SalespersonMemberId,
    string SalespersonName,
    bool IsActiveAffiliation,
    int MeetingsRequested,
    int MeetingsHeld,
    int NoShows,
    int ActiveOpportunities,
    int OrdersPlaced,
    decimal OrderValue,
    int MissingLogCount);

public sealed record SalesTeamReportDto(
    DateOnly FromDate,
    DateOnly ToDate,
    int MeetingsRequested,
    int MeetingsConfirmed,
    int MeetingsHeld,
    int NoShows,
    int CancelledOrDeclined,
    int TotalOrders,
    decimal TotalOrderValue,
    decimal ConversionRatePercent,
    SalesReportStageCountDto[] PipelineByStage,
    SalesReportProductCountDto[] TopProducts,
    SalesReportLostReasonDto[] ClosedLostReasons,
    SalesReportAttentionItemDto[] AttentionRequired,
    SalesReportTerritoryCoverageDto[] TerritoryCoverage,
    SalesReportPersonRowDto[] Salespeople);

public sealed record SalesCoachingNoteDto(Guid Id, string Note, DateTimeOffset CreatedAtUtc);

public sealed record SalespersonDrillDownMeetingLogDto(
    Guid MeetingId,
    string RetailerName,
    DateTimeOffset ProposedStartUtc,
    MeetingAttendanceOutcome AttendanceOutcome,
    MeetingOverallResult OverallResult,
    string? Notes,
    bool OrderPlaced);

public sealed record SalespersonDrillDownOpportunityDto(
    Guid Id, string RetailerName, OpportunityStage Stage, string? ClosedLostReason, DateTimeOffset LastActivityAtUtc);

public sealed record SalespersonDrillDownTaskDto(
    Guid Id, string Title, DateTimeOffset DueAtUtc, bool IsOverdue, string? Notes);

public sealed record SalespersonDrillDownDto(
    DateOnly FromDate,
    DateOnly ToDate,
    SalesReportPersonRowDto Summary,
    SalespersonDrillDownMeetingLogDto[] MeetingLogs,
    SalespersonDrillDownOpportunityDto[] Opportunities,
    SalespersonDrillDownTaskDto[] OverdueFollowUpTasks,
    SalesCoachingNoteDto[] CoachingNotes);

public sealed record AddCoachingNoteInput(string Note);

[JsonConverter(typeof(JsonStringEnumConverter<VisitOutcome>))]
public enum VisitOutcome
{
    NoOrder = 1,
    OrderPlaced = 2,
    FollowUpRequired = 3
}

public sealed record OutOfTerritoryVisitDto(
    Guid VisitId,
    Guid SalespersonMemberId,
    string SalespersonName,
    string[] AssignedPrimaryTerritories,
    Guid LocationId,
    string LocationName,
    string LocationCounty,
    DateTimeOffset VisitedAtUtc,
    VisitOutcome Outcome,
    bool OrderResulted,
    Guid? LinkedOrderId);

public sealed record OutOfTerritoryOrderDto(
    Guid OrderId,
    string Indicator,
    Guid SalespersonMemberId,
    string SalespersonName,
    string[] AssignedPrimaryTerritories,
    Guid LocationId,
    string LocationName,
    string LocationCounty,
    DateTimeOffset OrderPlacedAtUtc,
    decimal OrderTotal);

public sealed record OutOfTerritoryReportDto(
    DateOnly FromDate,
    DateOnly ToDate,
    bool HasActivity,
    OutOfTerritoryVisitDto[] Visits,
    OutOfTerritoryOrderDto[] Orders);
