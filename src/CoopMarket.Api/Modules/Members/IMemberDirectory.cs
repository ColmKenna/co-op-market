namespace CoopMarket.Api.Modules.Members;

/// <summary>What other modules may ask about members.</summary>
internal interface IMemberDirectory
{
    Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <returns>The members' public names, by ID.</returns>
    Task<Dictionary<Guid, string>> FindNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <returns>The member behind an account, or null when it has no profile.</returns>
    Task<Guid?> FindIdAsync(string accountId, CancellationToken cancellationToken);
}

internal sealed record MemberSummary(Guid Id, string DisplayName);
