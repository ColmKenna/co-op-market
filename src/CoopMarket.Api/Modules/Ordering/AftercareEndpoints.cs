using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.Modules.Ordering;

internal sealed record DisputeInput(string? Text);

/// <param name="Positions">The lines that the buyer doesn't want any more.</param>
internal sealed record WithdrawalInput(int[]? Positions);

/// <summary>What both sides can do after an order was sent, also while they are suspended.</summary>
internal static class AftercareEndpoints
{
    public static void MapAftercareEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/orders/{id:guid}")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(OrderingModule.Name);
        group.MapPost("/receipt", ConfirmAsync).AllowWhileSuspended();
        group.MapPut("/dispute/messages/{messageId:guid}", WriteAsync).AllowWhileSuspended();
        group.MapPost("/dispute/closing", CloseAsync).AllowWhileSuspended();
        group.MapPut("/withdrawals/{withdrawalId:guid}", WithdrawAsync).AllowWhileSuspended();
    }

    private static async Task<IResult> ConfirmAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Aftercare aftercare, CancellationToken token) =>
        await members.FindAsync(user, token) is { } member
            ? Answer(await aftercare.ConfirmAsync(id, member.Id, token))
            : Results.Forbid();

    private static async Task<IResult> WriteAsync(
        Guid id, Guid messageId, DisputeInput input, ClaimsPrincipal user, IMemberDirectory members, Aftercare aftercare,
        CancellationToken token)
    {
        if (SettlementRules.CheckReason("message", input.Text, "Write a message.", DisputeMessage.TextLimit) is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);
        return await members.FindAsync(user, token) is { } member
            ? Answer(await aftercare.WriteAsync(id, messageId, member.Id, input.Text!, token))
            : Results.Forbid();
    }

    private static async Task<IResult> CloseAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Aftercare aftercare, CancellationToken token) =>
        await members.FindAsync(user, token) is { } member
            ? Answer(await aftercare.CloseAsync(id, member.Id, token))
            : Results.Forbid();

    private static async Task<IResult> WithdrawAsync(
        Guid id, Guid withdrawalId, WithdrawalInput input, ClaimsPrincipal user, IMemberDirectory members, Aftercare aftercare,
        CancellationToken token)
    {
        if (input.Positions is not { Length: > 0 } positions)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["positions"] = ["Choose at least one product."] });
        return await members.FindAsync(user, token) is { } member
            ? Answer(await aftercare.WithdrawAsync(id, withdrawalId, member.Id, positions, token))
            : Results.Forbid();
    }

    private static IResult Answer(AftercareResult result) =>
        result == AftercareResult.NotFound ? Results.NotFound() : ApiResults.NoContentOrConflict(result == AftercareResult.Done);
}
