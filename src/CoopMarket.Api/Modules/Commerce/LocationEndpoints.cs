using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Commerce;

internal static class LocationEndpoints
{
    public static void MapLocationEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder wholesaler = app.MapGroup("/api/v1/commerce/locations")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Wholesaler)
            .WithTags(CommerceModule.Name);

        wholesaler.MapGet("/", ListForWholesalerAsync);
        wholesaler.MapPost("/", CreateAsync);
        wholesaler.MapPut("/{id:guid}/primary-salesperson", AssignPrimaryAsync);

        RouteGroupBuilder salesperson = app.MapGroup("/api/v1/locations")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Salesperson)
            .WithTags(CommerceModule.Name);

        salesperson.MapGet("/mine", GetMineAsync);
        salesperson.MapGet("/search", SearchAsync);
        salesperson.MapPost("/mine/{locationId:guid}", SelfAssignAsync);
        salesperson.MapDelete("/mine/{locationId:guid}", RemoveMineAsync);
    }

    private static async Task<IResult> ListForWholesalerAsync(
        ClaimsPrincipal user, IMemberDirectory members, TradeLocations locations, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await locations.ListForWholesalerAsync(member.Id, token);
    }

    private static async Task<IResult> CreateAsync(
        CreateTradeLocationInput input, ClaimsPrincipal user, IMemberDirectory members, TradeLocations locations, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await locations.CreateAsync(member.Id, input, token);
    }

    private static async Task<IResult> AssignPrimaryAsync(
        Guid id, AssignPrimarySalespersonInput input, ClaimsPrincipal user, IMemberDirectory members, TradeLocations locations, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await locations.AssignPrimarySalespersonAsync(id, member.Id, input, token);
    }

    private static async Task<IResult> GetMineAsync(
        string? query, ClaimsPrincipal user, IMemberDirectory members, TradeLocations locations, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await locations.GetMyLocationsAsync(member.Id, query, token);
    }

    private static async Task<IResult> SearchAsync(
        string? query, Guid? wholesalerId, ClaimsPrincipal user, IMemberDirectory members, TradeLocations locations, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await locations.SearchForSalespersonAsync(member.Id, query, wholesalerId, token);
    }

    private static async Task<IResult> SelfAssignAsync(
        Guid locationId, ClaimsPrincipal user, IMemberDirectory members, TradeLocations locations, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await locations.SelfAssignAsync(locationId, member.Id, token);
    }

    private static async Task<IResult> RemoveMineAsync(
        Guid locationId, bool? confirmAdminAssigned, ClaimsPrincipal user, IMemberDirectory members, TradeLocations locations, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await locations.RemoveMineAsync(locationId, member.Id, confirmAdminAssigned ?? false, token);
    }
}
