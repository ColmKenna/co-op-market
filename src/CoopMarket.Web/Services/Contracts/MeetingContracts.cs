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
    Expired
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
    MeetingProductRefDto[] ProductReferences);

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
