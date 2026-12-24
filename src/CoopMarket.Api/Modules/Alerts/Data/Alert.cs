using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Alerts.Data;

/// <summary>What happened. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AlertKind>))]
public enum AlertKind
{
    RequestReceived = 0,
    RequestAccepted = 1,
    RequestDeclined = 2,

    /// <summary>Urgent, until the request is extended, answered or closed.</summary>
    RequestExpiring = 3,

    RequestExpired = 4,

    /// <summary>The only kind whose subject is a listing. The others are about a request or its exchange, which share an ID.</summary>
    ListingChanged = 5,

    /// <summary>A request closed because its listing was deleted.</summary>
    ListingRemoved = 6,

    /// <summary>Stands for every message since the member last looked.</summary>
    MessageReceived = 7,

    TermsProposed = 8,
    TermsAgreed = 9,
    ExchangeAbandoned = 10,
    ExchangeCancelled = 11
}

/// <summary>Something a member should know about.</summary>
internal sealed class Alert
{
    public const int TitleMaxLength = 100;

    /// <summary>Chosen by the sender, so that delivering the same alert twice makes one.</summary>
    public required Guid Id { get; init; }

    /// <summary>Who it is for.</summary>
    public required Guid MemberId { get; init; }

    public required AlertKind Kind { get; init; }

    /// <summary>What to open.</summary>
    public required Guid SubjectId { get; init; }

    /// <summary>The listing's title at the time.</summary>
    public required string Title { get; init; }

    /// <summary>Whose action it was, or null. Kept as an ID so that their name is never copied.</summary>
    public Guid? ActorId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>Whether it stays at the top of the list until something is done about it.</summary>
    public bool IsUrgent { get; init; }

    public bool IsSeen { get; init; }
}
