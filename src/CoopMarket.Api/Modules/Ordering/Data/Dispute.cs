namespace CoopMarket.Api.Modules.Ordering.Data;

/// <summary>A buyer says that something is wrong with an order. The two sides settle it themselves.</summary>
internal sealed class Dispute
{
    public Guid OrderId { get; init; }
    public DateTimeOffset OpenedAtUtc { get; init; }
    public DateTimeOffset LastMessageAtUtc { get; set; }

    /// <summary>When both were told that it closes soon. A new message clears it.</summary>
    public DateTimeOffset? WarnedAtUtc { get; set; }

    public DateTimeOffset? ClosedAtUtc { get; set; }

    /// <summary>Otherwise it closed because nobody wrote for a while.</summary>
    public bool IsClosedByBuyer { get; set; }

    public bool IsOpen => ClosedAtUtc is null;

    /// <summary>The first one says what is wrong.</summary>
    public List<DisputeMessage> Messages { get; init; } = [];
}

internal sealed class DisputeMessage
{
    public const int TextLimit = 2000;

    /// <summary>Chosen by the page, so that sending it twice writes it once.</summary>
    public Guid Id { get; init; }

    public Guid OrderId { get; init; }
    public bool IsFromBuyer { get; init; }
    public required string Text { get; init; }
    public DateTimeOffset SentAtUtc { get; init; }
}

/// <summary>A private customer changed their mind about the lines that name it.</summary>
internal sealed class Withdrawal
{
    /// <summary>How long the buyer has to send the goods back, and the seller to pay the money back.</summary>
    public const int DaysToSettle = 14;

    /// <summary>Chosen by the page, so that sending it twice counts once.</summary>
    public Guid Id { get; init; }

    public Guid OrderId { get; init; }
    public DateTimeOffset AtUtc { get; init; }
}
