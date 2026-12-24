using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members.Data;

namespace CoopMarket.Api.Modules.Members;

internal static class MembersEndpoints
{
    public static void MapMembersEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder members = app.MapGroup("/api/v1/members")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(MembersModule.Name);

        members.MapPut("/me", CreateOwnProfileAsync);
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

        return Results.Ok(MemberResponse.From(await profiles.GetOrCreateAsync(accountId, displayName, cancellationToken)));
    }

    private static async Task<IResult> GetProfileAsync(Guid id, MemberProfiles profiles, CancellationToken cancellationToken) =>
        await profiles.FindAsync(id, cancellationToken) is { } member
            ? Results.Ok(MemberResponse.From(member))
            : Results.NotFound();
}

internal sealed record CreateProfileRequest(string? DisplayName);

internal sealed record MemberResponse(Guid Id, string DisplayName, DateTimeOffset JoinedAtUtc)
{
    public static MemberResponse From(Member member) => new(member.Id, member.DisplayName, member.JoinedAtUtc);
}
