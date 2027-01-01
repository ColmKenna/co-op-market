using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Commerce;

internal static class PipelineEndpoints
{
    public static void MapPipelineEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/pipeline")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Salesperson)
            .WithTags(CommerceModule.Name);

        group.MapGet("/", GetBoardAsync);
        group.MapPost("/", CreateAsync);
        group.MapGet("/{id:guid}", GetDetailAsync);
        group.MapPut("/{id:guid}/stage", ChangeStageAsync);
    }

    private static async Task<IResult> GetBoardAsync(
        Guid? wholesalerId, ClaimsPrincipal user, IMemberDirectory members, SalesPipeline pipeline, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return Results.Ok(await pipeline.GetBoardAsync(member.Id, wholesalerId, token));
    }

    private static async Task<IResult> CreateAsync(
        CreateOpportunityInput input, ClaimsPrincipal user, IMemberDirectory members, SalesPipeline pipeline, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await pipeline.CreateAsync(member.Id, input, token);
    }

    private static async Task<IResult> GetDetailAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, SalesPipeline pipeline, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await pipeline.GetDetailAsync(id, member.Id, token);
    }

    private static async Task<IResult> ChangeStageAsync(
        Guid id, ChangeOpportunityStageInput input, ClaimsPrincipal user, IMemberDirectory members, SalesPipeline pipeline, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await pipeline.ChangeStageAsync(id, member.Id, input, token);
    }
}
