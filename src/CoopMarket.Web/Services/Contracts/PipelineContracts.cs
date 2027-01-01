using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

[JsonConverter(typeof(JsonStringEnumConverter<OpportunityStage>))]
public enum OpportunityStage
{
    Prospecting = 1,
    Contacted = 2,
    MeetingScheduled = 3,
    MeetingHeld = 4,
    ProposalSent = 5,
    OrderPlaced = 6,
    ClosedLost = 7
}

public static class OpportunityStageLabels
{
    public static readonly OpportunityStage[] All =
    [
        OpportunityStage.Prospecting,
        OpportunityStage.Contacted,
        OpportunityStage.MeetingScheduled,
        OpportunityStage.MeetingHeld,
        OpportunityStage.ProposalSent,
        OpportunityStage.OrderPlaced,
        OpportunityStage.ClosedLost
    ];

    public static string Label(OpportunityStage stage) => stage switch
    {
        OpportunityStage.Prospecting => "Prospecting",
        OpportunityStage.Contacted => "Contacted",
        OpportunityStage.MeetingScheduled => "Meeting Scheduled",
        OpportunityStage.MeetingHeld => "Meeting Held",
        OpportunityStage.ProposalSent => "Proposal Sent",
        OpportunityStage.OrderPlaced => "Order Placed",
        OpportunityStage.ClosedLost => "Closed Lost",
        _ => stage.ToString()
    };
}

public sealed record CreateOpportunityInput(Guid WholesalerBusinessId, Guid RetailerBusinessId);

public sealed record ChangeOpportunityStageInput(string Stage, string? ClosedLostReason = null);

public sealed record PipelineOpportunityDto(
    Guid Id,
    Guid WholesalerBusinessId,
    string WholesalerName,
    Guid RetailerBusinessId,
    string RetailerName,
    string RetailerPlace,
    OpportunityStage Stage,
    string? ClosedLostReason,
    DateTimeOffset LastActivityAtUtc,
    bool IsGoneCold,
    int DaysSinceActivity,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record PipelineBoardDto(
    PipelineOpportunityDto[] Items,
    MeetingWholesalerOptionDto[] AffiliatedWholesalers,
    Guid? WholesalerFilter);

public sealed record OpportunityTransitionDto(
    Guid Id,
    OpportunityStage? FromStage,
    OpportunityStage ToStage,
    string? Reason,
    bool IsAutomatic,
    DateTimeOffset ChangedAtUtc);

public sealed record OpportunityMeetingDto(
    Guid Id,
    DateTimeOffset ProposedStartUtc,
    int DurationMinutes,
    MeetingLocationType LocationType,
    MeetingStatus Status,
    string Agenda,
    MeetingAttendanceOutcome? AttendanceOutcome,
    MeetingOverallResult? OverallResult,
    string? LogNotes,
    bool OrderPlaced);

public sealed record OpportunityTaskDto(
    Guid Id,
    string Title,
    DateTimeOffset StartUtc,
    int DurationMinutes,
    bool IsCompleted,
    string? Notes);

public sealed record OpportunityDetailDto(
    PipelineOpportunityDto Opportunity,
    OpportunityTransitionDto[] Transitions,
    OpportunityMeetingDto[] Meetings,
    OpportunityTaskDto[] FollowUpTasks,
    string[] ProductsDiscussed,
    BriefingOrderDto[] LinkedOrders,
    decimal TotalOrderValue);
