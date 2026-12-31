using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>Nobody can handle a case, claim or refund that they are part of. Every endpoint that acts on one asks here.</summary>
internal static class ModeratorAccess
{
    /// <param name="user">Who asks. The endpoint's policy already made sure that they are a moderator.</param>
    /// <param name="members">Finds the moderator's own profile, if they have one.</param>
    /// <param name="find">Reads what they want to act on. Runs at the same time as the search for their profile.</param>
    /// <param name="isParty">Whether a member is part of it.</param>
    /// <param name="act">Does it, with the moderator's account ID for the record.</param>
    public static async Task<IResult> AsModeratorAsync<T>(
        this ClaimsPrincipal user, IMemberDirectory members, Func<Task<T?>> find, Func<T, Guid, bool> isParty,
        Func<T, string, Task<IResult>> act, CancellationToken cancellationToken) where T : class
    {
        if (!user.TryGetAccountId(out string? accountId))
            return Results.Forbid();

        Task<T?> subjectTask = find();
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(subjectTask, memberTask);

        if (await subjectTask is not { } subject)
            return Results.NotFound();
        if (await memberTask is { } member && isParty(subject, member.Id))
            return Results.Forbid();

        return await act(subject, accountId);
    }
}
