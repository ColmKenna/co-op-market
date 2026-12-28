using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Ordering;

internal sealed record CartQuantity(int Quantity);

internal static class CartEndpoints
{
    public static void MapCartEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/cart")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(
                CommerceRole.Customer, CommerceRole.Retailer, CommerceRole.Wholesaler, CommerceRole.Salesperson)
            .WithTags(OrderingModule.Name);
        group.MapGet("/", ShowAsync);
        group.MapGet("/count", CountAsync);
        group.MapPost("/products/{id:guid}", AddAsync);
        group.MapPut("/products/{id:guid}", SetQuantityAsync);
        group.MapDelete("/products/{id:guid}", RemoveAsync);
        group.MapPost("/repair", RepairAsync);
        group.MapPost("/reopening", ReopenAsync);
        group.MapPost("/orders/{id:guid}", CopyOrderAsync);
    }

    private static Task<IResult> ShowAsync(
        HttpContext context, IMemberDirectory members, Carts carts, CancellationToken token) =>
        AsBuyerAsync(context, members, async (member, role) =>
            Results.Ok(await carts.ShowAsync(member, role, token)), token);

    private static Task<IResult> CountAsync(
        HttpContext context, IMemberDirectory members, Carts carts, CancellationToken token) =>
        AsBuyerAsync(context, members, async (member, role) =>
            Results.Ok(new { Count = await carts.CountAsync(member, role, token) }), token);

    private static Task<IResult> AddAsync(
        Guid id, CartQuantity input, HttpContext context, IMemberDirectory members, Carts carts, CancellationToken token) =>
        AsBuyerAsync(context, members, async (member, role) =>
            Answer(await carts.AddAsync(member, role, id, input.Quantity, token)), token);

    private static Task<IResult> SetQuantityAsync(
        Guid id, CartQuantity input, HttpContext context, IMemberDirectory members, Carts carts, CancellationToken token) =>
        AsBuyerAsync(context, members, async (member, role) =>
            Answer(await carts.SetQuantityAsync(member, role, id, input.Quantity, token)), token);

    private static Task<IResult> RemoveAsync(
        Guid id, HttpContext context, IMemberDirectory members, Carts carts, CancellationToken token) =>
        AsBuyerAsync(context, members, async (member, role) =>
        {
            await carts.RemoveAsync(member, role, id, token);
            return Results.NoContent();
        }, token);

    private static Task<IResult> RepairAsync(
        HttpContext context, IMemberDirectory members, Carts carts, CancellationToken token) =>
        AsBuyerAsync(context, members, async (member, role) =>
            Results.Ok(await carts.RepairAsync(member, role, token)), token);

    private static Task<IResult> ReopenAsync(
        HttpContext context, IMemberDirectory members, Carts carts, CancellationToken token) =>
        AsBuyerAsync(context, members, async (member, role) =>
            ApiResults.NoContentOrConflict(await carts.ReopenAsync(member, role, token)), token);

    private static Task<IResult> CopyOrderAsync(
        Guid id, HttpContext context, IMemberDirectory members, Carts carts, CancellationToken token) =>
        AsBuyerAsync(context, members, async (member, role) =>
            await carts.CopyOrderAsync(member, role, id, token) is { } copy ? Results.Ok(copy) : Results.NotFound(), token);

    internal static async Task<IResult> AsBuyerAsync(
        HttpContext context, IMemberDirectory members, Func<Guid, CommerceRole, Task<IResult>> answer, CancellationToken token) =>
        context.GetActiveCommerceRole() is { } role && await members.FindAsync(context.User, token) is { } member
            ? await answer(member.Id, role)
            : Results.Forbid();

    private static IResult Answer(string? error) =>
        error is null
            ? Results.NoContent()
            : Results.ValidationProblem(new Dictionary<string, string[]> { ["quantity"] = [error] });
}
