using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MeetingStatus>))]
internal enum MeetingStatus
{
    Pending = 1,
    Confirmed = 2,
    Declined = 3,
    Rescheduling = 4,
    Cancelled = 5,
    Expired = 6,
    AwaitingLog = 7,
    Completed = 8
}

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MeetingLocationType>))]
internal enum MeetingLocationType
{
    InPerson = 1,
    Virtual = 2
}

/// <summary>A structured meeting invitation sent by a Salesperson to a Retailer on behalf of a single affiliated Wholesaler.</summary>
internal sealed class MeetingRequest
{
    public const int AgendaMaxLength = 500;
    public const int ReasonMaxLength = 500;
    public const int PrivateNotesMaxLength = 1000;
    public const int MaxProductReferences = 3;
    public const int MaxRescheduleRounds = 3;
    public const int PendingExpiryDays = 7;
    public const int MinDurationMinutes = 15;
    public const int MaxDurationMinutes = 240;

    public Guid Id { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public Guid RetailerBusinessId { get; init; }
    public Guid RetailerMemberId { get; init; }
    public DateTimeOffset ProposedStartUtc { get; set; }
    public int DurationMinutes { get; set; }
    public MeetingLocationType LocationType { get; init; }
    public required string Agenda { get; init; }
    public MeetingStatus Status { get; set; }
    public int RescheduleRoundCount { get; set; }
    public Guid ProposedByMemberId { get; set; }
    public string? CancelReason { get; set; }
    public string? DeclineReason { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? ConfirmedAtUtc { get; set; }
    public DateTimeOffset? CancelledAtUtc { get; set; }
    public DateTimeOffset? ExpiredAtUtc { get; set; }
    public DateTimeOffset? AwaitingLogSinceUtc { get; set; }
    public DateTimeOffset? LogReminderSentAtUtc { get; set; }
    public string? PrivatePrepNotes { get; set; }
    public byte[] Version { get; init; } = [];
    public List<MeetingProductReference> ProductReferences { get; } = [];
}

/// <summary>A snapshot of a Wholesaler product referenced in a meeting request.</summary>
internal sealed class MeetingProductReference
{
    public const int NameMaxLength = 160;

    public Guid MeetingRequestId { get; init; }
    public Guid ProductId { get; init; }
    public int Position { get; init; }
    public required string ProductName { get; init; }
    public Guid? ImageId { get; init; }
    public decimal? RetailerUnitPrice { get; init; }
}
