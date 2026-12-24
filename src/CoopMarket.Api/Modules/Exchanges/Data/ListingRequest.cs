using System.Text.Json.Serialization;
using CoopMarket.Api.Modules.Sharing.Data;

namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>How a request stands. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RequestStatus>))]
public enum RequestStatus
{
    /// <summary>Waiting for the owner's answer.</summary>
    Open = 0,

    /// <summary>The owner said yes, which opens an exchange between the two members.</summary>
    Accepted = 1,

    Declined = 2,
    Expired = 3,

    /// <summary>The listing was deleted before the owner answered.</summary>
    ListingRemoved = 4,

    /// <summary>Someone else collected the produce before the owner answered.</summary>
    ListingClosed = 5,

    /// <summary>One of the two members was suspended or left before the owner answered.</summary>
    MemberUnavailable = 6
}

/// <summary>A member asks for something that another member offers.</summary>
internal sealed class ListingRequest
{
    public const int PurposeMaxLength = 1000;
    public const int TimingMaxLength = 200;
    public const int DefaultDaysOpen = 7;
    public const int MaxDaysOpen = 30;

    /// <summary>Chosen by the caller, so that sending the same request twice makes one.</summary>
    public required Guid Id { get; init; }

    public required Guid ListingId { get; init; }

    /// <summary>The listing's kind and title when it was asked for. They outlast the listing.</summary>
    public required ListingKind ListingKind { get; init; }

    public required string ListingTitle { get; init; }

    /// <summary>Who offers the listing.</summary>
    public required Guid SharerId { get; init; }

    /// <summary>Who asks for it.</summary>
    public required Guid SeekerId { get; init; }

    public required string Purpose { get; init; }

    /// <summary>When the seeker would like it, in their words.</summary>
    public required string Timing { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset ExpiresAtUtc { get; set; }

    /// <summary>When to remind the seeker that it is about to expire, or null once that is done.</summary>
    public DateTimeOffset? RemindAtUtc { get; set; }

    public RequestStatus Status { get; set; }

    /// <summary>What the two members arrange, once the owner said yes.</summary>
    public Exchange? Exchange { get; set; }

    /// <summary>Changes with every save, so that two answers at the same moment can't both count.</summary>
    public byte[] Version { get; init; } = [];

    public bool IsParty(Guid memberId) => memberId == SeekerId || memberId == SharerId;

    public Guid OtherMember(Guid memberId) => memberId == SeekerId ? SharerId : SeekerId;

    /// <summary>The status at a moment. A request is over when its time is up, even before the job records it.</summary>
    public RequestStatus StatusAt(DateTimeOffset now) =>
        Status == RequestStatus.Open && ExpiresAtUtc <= now ? RequestStatus.Expired : Status;

    /// <summary>A day before the end, or later when the request is open for less than four days.</summary>
    public static DateTimeOffset ReminderFor(DateTimeOffset from, DateTimeOffset expires) =>
        expires - TimeSpan.FromTicks(Math.Min(TimeSpan.TicksPerDay, (expires - from).Ticks / 4));
}
