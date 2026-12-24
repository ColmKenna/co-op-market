namespace CoopMarket.Api.Modules.Members;

/// <summary>What other modules may ask about members' verification.</summary>
internal interface IVerifications
{
    /// <returns>What was checked about each member, by ID. Members about whom nothing was checked are left out.</returns>
    Task<Dictionary<Guid, VerificationSummary>> FindAsync(
        IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);
}

/// <param name="IdentityAtUtc">When an administrator approved their identity, or null.</param>
/// <param name="AddressAtUtc">When an administrator approved their address, or null.</param>
/// <param name="HasMoved">Whether they chose another town after the address was checked.</param>
internal sealed record VerificationSummary(DateTimeOffset? IdentityAtUtc, DateTimeOffset? AddressAtUtc, bool HasMoved);
