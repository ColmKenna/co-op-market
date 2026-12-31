using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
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
        members.MapDelete("/me", DeleteAsync).AllowWhileSuspended().AllowWhileLeaving();
        members.MapPost("/me/pause", PauseAsync).AllowWhileSuspended().AllowWhileLeaving();
        members.MapPost("/me/reopen", ReopenAsync).AllowWhileSuspended().AllowWhileLeaving();
        members.MapPut("/me/area", SetAreaAsync);
        members.MapPost("/me/area-prompt", TakeAreaPromptAsync).AllowWhileSuspended();
        members.MapGet("/me/blocks", GetBlocksAsync);
        members.MapPut("/{id:guid}/block", BlockAsync).AllowWhileSuspended();
        members.MapDelete("/{id:guid}/block", UnblockAsync).AllowWhileSuspended();
        members.MapGet("/{id:guid}", GetProfileAsync);
        members.MapPut("/{id:guid}/champion", SetChampionAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.AdminApiScopePolicy);
        members.MapPut("/{id:guid}/vouch", VouchAsync);
        members.MapDelete("/{id:guid}/vouch", WithdrawVouchAsync).AllowWhileSuspended();
    }

    private static async Task<IResult> CreateOwnProfileAsync(
        CreateProfileRequest request, ClaimsPrincipal user, MemberProfiles profiles, CancellationToken cancellationToken)
    {
        // An application's own token has no account behind it.
        if (!user.TryGetAccountId(out string? accountId))
            return Results.Forbid();

        string displayName = request.DisplayName?.Trim() ?? "";
        if (displayName.Length is 0 or > Member.DisplayNameMaxLength)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["displayName"] = [$"Enter a name of 1 to {Member.DisplayNameMaxLength} characters."]
            });

        return Results.Ok(MemberResponse.From(await profiles.GetOrCreateAsync(accountId, displayName, cancellationToken), user));
    }

    /// <summary>Starts deleting the account of whoever asks. Their data goes within a few minutes, and there is no way back.</summary>
    private static async Task<IResult> DeleteAsync(
        ClaimsPrincipal user, HttpContext context, Departures departures, TimeProvider clock, CancellationToken cancellationToken)
    {
        // Someone has to stay to run the site, so staff lose their role first.
        if (!user.TryGetAccountId(out string? accountId) || CoopMarketAuthPolicies.IsStaff(user))
            return Results.Forbid();

        if (FreshSignIn.Require(user, context, clock) is { } signInAgain)
            return signInAgain;

        return await departures.StartAsync(accountId, cancellationToken) switch
        {
            DepartureResult.Started => Results.Accepted(),
            DepartureResult.Unfinished => Results.Conflict(),
            _ => Results.NotFound()
        };
    }

    /// <summary>Pauses the member's account for 90 days before permanent deletion.</summary>
    private static async Task<IResult> PauseAsync(
        ClaimsPrincipal user, HttpContext context, Departures departures, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out string? accountId) || CoopMarketAuthPolicies.IsStaff(user))
            return Results.Forbid();

        if (FreshSignIn.Require(user, context, clock) is { } signInAgain)
            return signInAgain;

        return await departures.StartPauseAsync(accountId, cancellationToken) switch
        {
            DepartureResult.Started => Results.Accepted(),
            DepartureResult.Unfinished => Results.Conflict(),
            _ => Results.NotFound()
        };
    }

    /// <summary>Reopens a paused account before its 90-day permanent deletion date.</summary>
    private static async Task<IResult> ReopenAsync(
        ClaimsPrincipal user, Departures departures, CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out string? accountId))
            return Results.Forbid();

        return await departures.ReopenAsync(accountId, cancellationToken) switch
        {
            ReopenResult.Reopened => Results.NoContent(),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> SetAreaAsync(
        SetAreaRequest request, ClaimsPrincipal user, MemberProfiles profiles, PlaceDirectory places,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out string? accountId))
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
            user.TryGetAccountId(out string? accountId) &&
            await profiles.TakeAreaPromptAsync(accountId, cancellationToken)));

    private static async Task<IResult> GetProfileAsync(
        Guid id, ClaimsPrincipal user, MemberProfileReader profiles, CancellationToken cancellationToken) =>
        await profiles.FindAsync(id, user, cancellationToken) is { } profile
            ? Results.Ok(profile)
            : Results.NotFound();

    private static async Task<IResult> SetChampionAsync(
        Guid id, SetChampionRequest request, MemberProfiles profiles, CancellationToken cancellationToken) =>
        await profiles.SetCommunityChampionAsync(id, request.IsChampion, cancellationToken)
            ? Results.NoContent()
            : Results.NotFound();

    /// <summary>The answer is 409 when whoever asks isn't verified or a Community Champion.</summary>
    private static async Task<IResult> VouchAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory directory, MemberProfiles profiles,
        IMemberExchanges exchanges, Vouches vouches, CancellationToken cancellationToken)
    {
        if (await directory.FindAsync(user, cancellationToken) is not { } author || author.Id == id)
            return Results.Forbid();
        if (await directory.FindVisibleAsync(id, user, cancellationToken) is null)
            return Results.NotFound();

        bool isDesignatedChampion = user.HasClaim("role", CoopMarketAuthPolicies.CommunityChampionRole) ||
                                    await profiles.IsCommunityChampionAsync(author.Id, cancellationToken);
        bool isChampionVouch = isDesignatedChampion && !await exchanges.HasCompletedExchangeAsync(id, cancellationToken);
        if (!isChampionVouch && !await vouches.MayVouchAsync(author.Id, cancellationToken))
            return Results.Conflict();

        await vouches.GiveAsync(author.Id, id, isChampionVouch, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> GetBlocksAsync(
        ClaimsPrincipal user, IMemberDirectory directory, Blocks blocks, CancellationToken cancellationToken) =>
        await directory.FindAsync(user, cancellationToken) is { } member
            ? Results.Ok(await blocks.FindOwnAsync(member.Id, cancellationToken))
            : Results.Forbid();

    private static async Task<IResult> BlockAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory directory, Blocks blocks, CancellationToken cancellationToken)
    {
        if (await directory.FindAsync(user, cancellationToken) is not { } member || member.Id == id)
            return Results.Forbid();
        if (await directory.FindVisibleAsync(id, user, cancellationToken) is null)
            return Results.NotFound();

        await blocks.BlockAsync(member.Id, id, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> UnblockAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory directory, Blocks blocks, CancellationToken cancellationToken)
    {
        if (await directory.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        await blocks.UnblockAsync(member.Id, id, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> WithdrawVouchAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory directory, Vouches vouches, CancellationToken cancellationToken)
    {
        if (await directory.FindAsync(user, cancellationToken) is not { } author)
            return Results.Forbid();

        await vouches.WithdrawAsync(author.Id, id, cancellationToken);
        return Results.NoContent();
    }
}

internal sealed record CreateProfileRequest(string? DisplayName);

internal sealed record SetAreaRequest(string? Place);

internal sealed record SetChampionRequest(bool IsChampion);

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

    /// <summary>Whether the member holds the Community Champion designation.</summary>
    public bool IsCommunityChampion { get; init; }

    /// <summary>Whether whoever asks may grant or remove Community Champion status.</summary>
    public bool CanManageChampion { get; init; }

    /// <summary>Who vouches for them. Only filled in when a profile is asked for.</summary>
    public VouchesResponse? Vouches { get; init; }

    /// <summary>Whether whoever asks blocked them. The other way round is never told.</summary>
    public bool IsBlockedByYou { get; init; }

    public static MemberResponse From(Member member, ClaimsPrincipal user) =>
        new(member.Id, member.DisplayName, member.JoinedAtUtc, member.Area?.Name,
            member.AccountId == user.GetAccountId());
}
