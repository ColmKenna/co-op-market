using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CalendarEntryKind>))]
internal enum CalendarEntryKind
{
    BlockedTime = 1,
    FollowUpTask = 2
}

/// <summary>Personal blocked time or post-meeting follow-up task on a Salesperson's calendar.</summary>
internal sealed class SalespersonCalendarEntry
{
    public const int TitleMaxLength = 160;
    public const int NotesMaxLength = 500;
    public const int RegionMaxLength = 80;
    public const int MinDurationMinutes = 15;
    public const int MaxDurationMinutes = 720;

    public Guid Id { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public CalendarEntryKind Kind { get; init; }
    public required string Title { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    public int DurationMinutes { get; set; }
    public Guid? WholesalerBusinessId { get; init; }
    public Guid? RelatedMeetingId { get; init; }
    public string? Region { get; init; }
    public bool IsCompleted { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}
