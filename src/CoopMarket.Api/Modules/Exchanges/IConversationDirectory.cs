namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What the Moderation module may ask about private conversations.</summary>
internal interface IConversationDirectory
{
    /// <returns>Whose conversation it is, or null. A request that nobody accepted has none.</returns>
    Task<ConversationParties?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Reads the newest messages, oldest first. Record who asks before calling it.</summary>
    Task<IReadOnlyList<ConversationMessage>> ReadAsync(Guid id, CancellationToken cancellationToken);
}

internal sealed record ConversationParties(Guid Id, Guid SeekerId, Guid SharerId, string ListingTitle)
{
    public bool IsParty(Guid memberId) => memberId == SeekerId || memberId == SharerId;

    public Guid OtherMember(Guid memberId) => memberId == SeekerId ? SharerId : SeekerId;
}

/// <param name="IsDeleted">Whether the text is gone, because its author left.</param>
/// <param name="AmountCents">The money in the terms it proposes, in euro cents, or null.</param>
internal sealed record ConversationMessage(
    Guid AuthorId, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted, int? AmountCents);
