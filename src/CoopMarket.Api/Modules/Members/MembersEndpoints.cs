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

        members.MapPut("/me", CreateOwnProfileAsync);
        members.MapPut("/me/area", SetAreaAsync);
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

    private static async Task<IResult> GetProfileAsync(
        Guid id, ClaimsPrincipal user, MemberProfiles profiles, CancellationToken cancellationToken) =>
        await profiles.FindAsync(id, cancellationToken) is { } member
            ? Results.Ok(MemberResponse.From(member, user))
            : Results.NotFound();
}

internal sealed record CreateProfileRequest(string? DisplayName);

internal sealed record SetAreaRequest(string? Place);

/// <param name="Id">The profile's ID, not the account's.</param>
/// <param name="DisplayName">The name other members see.</param>
/// <param name="JoinedAtUtc">When the profile was created.</param>
/// <param name="Area">The place the member chose, or null.</param>
/// <param name="IsYou">Whether the profile belongs to whoever asked.</param>
internal sealed record MemberResponse(Guid Id, string DisplayName, DateTimeOffset JoinedAtUtc, string? Area, bool IsYou)
{
    public static MemberResponse From(Member member, ClaimsPrincipal user) =>
        new(member.Id, member.DisplayName, member.JoinedAtUtc, member.Area?.Name,
            member.AccountId == user.FindFirstValue("sub"));
}
