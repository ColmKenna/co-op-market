using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>How an exchange stands. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExchangeStatus>))]
public enum ExchangeStatus
{
    /// <summary>The two members haven't agreed terms yet.</summary>
    Arranging = 0,

    /// <summary>Both members accepted the same terms.</summary>
    Agreed = 1,

    /// <summary>One of them ended it before they agreed.</summary>
    Abandoned = 2,

    /// <summary>One of them ended it after they agreed, and said why.</summary>
    Cancelled = 3
}

/// <summary>What two members arrange after the owner said yes to a request.</summary>
internal sealed class Exchange
{
    public const int ReasonMaxLength = 500;

    /// <summary>The same as the request's, because each accepted request opens one exchange.</summary>
    public required Guid Id { get; init; }

    public ListingRequest Request { get; init; } = null!;
    public ExchangeStatus Status { get; set; }

    /// <summary>The message with the terms that wait for the other member's answer, or null.</summary>
    public Guid? ProposalId { get; set; }

    /// <summary>The message with the terms that apply, or null until both accept some.</summary>
    public Guid? AgreedId { get; set; }

    public DateTimeOffset? AgreedAtUtc { get; set; }
    public Guid? ClosedById { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public string? CloseReason { get; set; }

    /// <summary>Whether the listing still has to be offered to others again. Saved with the end of the exchange, so it can't be forgotten.</summary>
    public bool MustReleaseListing { get; set; }

    /// <summary>Changes with every save, so that accepting and cancelling at the same moment can't both count.</summary>
    public byte[] Version { get; init; } = [];

    public bool IsOpen => Status is ExchangeStatus.Arranging or ExchangeStatus.Agreed;

    /// <summary>Ends the exchange.</summary>
    /// <param name="memberId">Who ends it.</param>
    /// <param name="reason">Why, or null.</param>
    /// <param name="now">The time.</param>
    public void Close(Guid memberId, string? reason, DateTimeOffset now)
    {
        Status = Status == ExchangeStatus.Agreed ? ExchangeStatus.Cancelled : ExchangeStatus.Abandoned;
        ProposalId = null;
        ClosedById = memberId;
        ClosedAtUtc = now;
        CloseReason = reason;
        MustReleaseListing = true;
    }
}

/// <summary>One message between the two members. It may carry terms.</summary>
internal sealed class ExchangeMessage
{
    public const int TextMaxLength = 2000;
    public const int InReturnMaxLength = 500;

    /// <summary>Chosen by the caller, so that sending the same message twice makes one.</summary>
    public required Guid Id { get; init; }

    public required Guid ExchangeId { get; init; }
    public required Guid AuthorId { get; init; }
    public required DateTimeOffset SentAtUtc { get; init; }

    /// <summary>What the member wrote. Empty when they only proposed terms.</summary>
    public required string Text { get; init; }

    /// <summary>What the seeker gives in return, in the member's words. Null when the message proposes nothing.</summary>
    public string? InReturn { get; init; }

    /// <summary>The day a lent item comes back. Null for produce, and when the message proposes nothing.</summary>
    public DateOnly? ReturnBy { get; init; }
}
