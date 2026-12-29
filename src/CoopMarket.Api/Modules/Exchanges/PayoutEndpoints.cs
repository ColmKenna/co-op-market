using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>How members get the money that others pay them. Suspended members too, because what was paid already is theirs.</summary>
internal static class PayoutEndpoints
{
    public static void MapPayoutEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder payouts = app.MapGroup("/api/v1/payouts")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);

        payouts.MapGet("/", GetAsync);
        payouts.MapPost("/link", StartAsync).AllowWhileSuspended();
        payouts.MapPost("/check", CheckAsync).AllowWhileSuspended();
    }

    private static async Task<IResult> GetAsync(
        ClaimsPrincipal user, Payouts payouts, IMemberDirectory members, CancellationToken cancellationToken) =>
        // Someone who has just joined may have no profile yet, and so no payouts.
        Results.Ok(await payouts.GetAsync((await members.FindAsync(user, cancellationToken))?.Id ?? Guid.Empty, cancellationToken));

    private static async Task<IResult> StartAsync(
        ClaimsPrincipal user, Payouts payouts, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out string? signInId) || await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        return await payouts.StartAsync(member.Id, signInId, cancellationToken) is { } url
            ? Results.Ok(new PayoutLinkResponse(url))
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> CheckAsync(
        ClaimsPrincipal user, Payouts payouts, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        return await payouts.CheckAsync(member.Id, cancellationToken)
            ? Results.NoContent()
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}
