using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Members;

/// <summary>What other modules may ask about members. Someone who is deleting their account counts as gone.</summary>
internal interface IMemberDirectory
{
    Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <returns>The members' public names, by ID.</returns>
    Task<Dictionary<Guid, string>> FindNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <returns>The members' sign-in account IDs, by profile ID. Departing members are omitted.</returns>
    Task<Dictionary<Guid, string>> FindAccountIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <returns>The member behind an account, or null when it has no profile.</returns>
    Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken);
}

internal static class MemberDirectoryExtensions
{
    /// <returns>The signed-in member, or null for a visitor, an application or an account without a profile.</returns>
    public static async Task<MemberSummary?> FindAsync(
        this IMemberDirectory members, ClaimsPrincipal user, CancellationToken cancellationToken) =>
        user.FindFirstValue("sub") is { Length: > 0 } accountId
            ? await members.FindByAccountAsync(accountId, cancellationToken)
            : null;

    /// <summary>Finds someone whose profile may be shown. A suspended member's is hidden from everyone but themselves and the staff.</summary>
    public static async Task<MemberSummary?> FindVisibleAsync(
        this IMemberDirectory members, Guid id, ClaimsPrincipal user, CancellationToken cancellationToken) =>
        await members.FindAsync(id, cancellationToken) is { } member &&
        (!member.IsSuspended || CoopMarketAuthPolicies.IsStaff(user) || (await members.FindAsync(user, cancellationToken))?.Id == id)
            ? member
            : null;
}

/// <param name="Id">The profile's ID, not the account's.</param>
/// <param name="DisplayName">The name other members see.</param>
/// <param name="Area">The place the member chose, or null.</param>
/// <param name="IsSuspended">Whether an administrator suspended them. Only whoever has an item of theirs on loan, or lent them one, may learn it.</param>
internal sealed record MemberSummary(Guid Id, string DisplayName, Area? Area, bool IsSuspended = false)
{
    /// <returns>Roughly how far apart two members are, or null when either has no location or they are the same person.</returns>
    public int? DistanceKmFrom(MemberSummary? other) =>
        other is null || other.Id == Id || Area is null || other.Area is null ? null : Area.DistanceKmTo(other.Area);
}
