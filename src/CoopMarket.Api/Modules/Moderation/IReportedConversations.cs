namespace CoopMarket.Api.Modules.Moderation;

/// <summary>What the Exchanges module may ask about reports.</summary>
internal interface IReportedConversations
{
    /// <returns>Which of these conversations a moderator still has to decide about.</returns>
    Task<List<Guid>> FindOpenAsync(IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken);
}
