using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Members;

internal static class MembersEndpoints
{
    public static void MapMembersEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder members = app.MapGroup("/api/v1/members")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(MembersModule.Name);

        members.MapPut("/me", CreateOwnProfileAsync).AllowWhileSuspended(); // it never changes a profile
        members.MapPut("/me/area", SetAreaAsync);
        members.MapPost("/me/area-prompt", TakeAreaPromptAsync).AllowWhileSuspended();
        members.MapGet("/{id:guid}", GetProfileAsync);
    }

    private static async Task<IResult> CreateOwnProfileAsync(
        CreateProfileRequest request, ClaimsPrincipal user, MemberProfiles profiles, CancellationToken cancellationToken)
    {
        // An application's own token has no account behind it.
        if (user.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return Results.Forbid();

        string displayName = request.DisplayName?.Trim() ?? "";
        if (displayName.Length is 0 or > Member.DisplayNameMaxLength)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["displayName"] = [$"Enter a name of 1 to {Member.DisplayNameMaxLength} characters."]
            });

        return Results.Ok(MemberResponse.From(await profiles.GetOrCreateAsync(accountId, displayName, cancellationToken), user));
    }

    private static async Task<IResult> SetAreaAsync(
        SetAreaRequest request, ClaimsPrincipal user, MemberProfiles profiles, PlaceDirectory places,
        CancellationToken cancellationToken)
    {
        if (user.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return Results.Forbid();

        if (places.Find(request.Place) is not { } area)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["place"] = [PlacesEndpoints.Unknown] });

        return await profiles.SetAreaAsync(accountId, area, cancellationToken) is { } member
            ? Results.Ok(MemberResponse.From(member, user))
            : Results.NotFound();
    }

    private static async Task<IResult> TakeAreaPromptAsync(
        ClaimsPrincipal user, MemberProfiles profiles, CancellationToken cancellationToken) =>
        Results.Ok(new AreaPromptResponse(
            user.FindFirstValue("sub") is { Length: > 0 } accountId &&
            await profiles.TakeAreaPromptAsync(accountId, cancellationToken)));

    private static async Task<IResult> GetProfileAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory directory, MemberProfiles profiles, Verifications verifications,
        CancellationToken cancellationToken)
    {
        if (await profiles.FindAsync(id, cancellationToken) is not { } member ||
            await directory.FindVisibleAsync(id, user, cancellationToken) is not { } summary)
            return Results.NotFound();

        MemberSummary? viewer = await directory.FindAsync(user, cancellationToken);
        return Results.Ok(MemberResponse.From(member, user) with
        {
            DistanceKm = viewer?.DistanceKmFrom(summary),
            Verification = (await verifications.FindAsync([id], cancellationToken)).GetValueOrDefault(id),
            IsVerificationPending = await verifications.FindPendingAsync(id, cancellationToken) is not null,
            IsSuspended = summary.IsSuspended,
            CanSuspend = user.HasClaim("role", CoopMarketAuthPolicies.SysAdminRole) && viewer?.Id != id
        });
    }
}

internal sealed record CreateProfileRequest(string? DisplayName);

internal sealed record SetAreaRequest(string? Place);

/// <param name="Show">Whether to ask the member for their location now.</param>
internal sealed record AreaPromptResponse(bool Show);

/// <param name="Id">The profile's ID, not the account's.</param>
/// <param name="DisplayName">The name other members see.</param>
/// <param name="JoinedAtUtc">When the profile was created.</param>
/// <param name="Area">The place the member chose, or null.</param>
/// <param name="IsYou">Whether the profile belongs to whoever asked.</param>
internal sealed record MemberResponse(Guid Id, string DisplayName, DateTimeOffset JoinedAtUtc, string? Area, bool IsYou)
{
    /// <summary>Roughly how far the member is from whoever asked, or null when that isn't known.</summary>
    public int? DistanceKm { get; init; }

    /// <summary>What was checked, or null when nothing was.</summary>
    public VerificationSummary? Verification { get; init; }

    public bool IsVerificationPending { get; init; }

    /// <summary>Whether an administrator suspended them. Everyone but themselves and the staff gets no profile then.</summary>
    public bool IsSuspended { get; init; }

    /// <summary>Whether whoever asks may suspend or reinstate them.</summary>
    public bool CanSuspend { get; init; }

    public static MemberResponse From(Member member, ClaimsPrincipal user) =>
        new(member.Id, member.DisplayName, member.JoinedAtUtc, member.Area?.Name,
            member.AccountId == user.FindFirstValue("sub"));
}
