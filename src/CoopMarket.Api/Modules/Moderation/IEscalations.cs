namespace CoopMarket.Api.Modules.Moderation;

/// <summary>What the Members module may do with the cases that moderators passed to an administrator.</summary>
internal interface IEscalations
{
    /// <param name="caseId">The case.</param>
    /// <param name="memberId">Who it should be about.</param>
    /// <param name="administratorId">The administrator's own profile, if any. They can't act on a case that they reported.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>Whether the case waits for this administrator's decision about the member.</returns>
    Task<bool> IsWaitingAsync(Guid caseId, Guid memberId, Guid? administratorId, CancellationToken cancellationToken);

    /// <summary>Settles every waiting case about a member, because they were suspended. Safe to repeat.</summary>
    /// <param name="memberId">Who was suspended.</param>
    /// <param name="accountId">The administrator's account.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    Task SettleForSuspendedAsync(Guid memberId, string accountId, CancellationToken cancellationToken);
}
