using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Commerce;

internal static class TerritoryEndpoints
{
    public static void MapTerritoryEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/commerce/territories")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Wholesaler)
            .WithTags(CommerceModule.Name);

        group.MapGet("/", ListAsync);
        group.MapPost("/", CreateAsync);
        group.MapPut("/{id:guid}", UpdateAsync);
        group.MapPost("/{id:guid}/deactivate", DeactivateAsync);
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal user, IMemberDirectory members, Territories territories, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await territories.ListAsync(member.Id, token);
    }

    private static async Task<IResult> CreateAsync(
        SaveTerritoryInput input, ClaimsPrincipal user, IMemberDirectory members, Territories territories, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await territories.CreateAsync(member.Id, input, token);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, SaveTerritoryInput input, ClaimsPrincipal user, IMemberDirectory members, Territories territories, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await territories.UpdateAsync(id, member.Id, input, token);
    }

    private static async Task<IResult> DeactivateAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Territories territories, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await territories.DeactivateAsync(id, member.Id, token);
    }
}
