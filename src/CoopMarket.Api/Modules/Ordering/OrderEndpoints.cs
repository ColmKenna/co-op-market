using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

/// <param name="IsYours">Whether the member bought it. Otherwise they sold it.</param>
/// <param name="OtherName">The seller for the buyer, and the buyer for the seller.</param>
internal sealed record OrderSummary(
    Guid Id, long Number, bool IsYours, string OtherName, decimal Total, DateTimeOffset PlacedAtUtc, OrderStatus Status,
    InvoiceStatus InvoiceStatus, DateOnly DueOn);

/// <summary>Shows orders to their buyer and their seller only, whichever role they act in, and also while they are suspended.</summary>
internal static class OrderEndpoints
{
    public static void MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/orders")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(OrderingModule.Name);
        group.MapGet("/unfinished", FindUnfinishedAsync);
        group.MapGet("/checkouts/{id:guid}", FindCheckoutAsync);
        group.MapGet("/{id:guid}", ShowAsync);
        group.MapGet("/{id:guid}/invoice", DownloadInvoiceAsync);
    }

    /// <summary>What stands in the way of deleting their account.</summary>
    private static async Task<IResult> FindUnfinishedAsync(
        ClaimsPrincipal user, IMemberDirectory members, Orders orders, CancellationToken token) =>
        await members.FindAsync(user, token) is { } member
            ? Results.Ok(await orders.FindUnfinishedAsync(member.Id, token))
            : Results.Forbid();

    /// <summary>The orders that the member just placed together.</summary>
    private static async Task<IResult> FindCheckoutAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, OrderingDbContext db, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        OrderSummary[] placed = await db.Orders.Where(order => order.BuyerId == member.Id && order.CheckoutId == id)
            .OrderBy(order => order.Number).Select(Orders.Summarize(member.Id)).ToArrayAsync(token);
        return placed.Length == 0 ? Results.NotFound() : Results.Ok(placed);
    }

    private static async Task<IResult> ShowAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Orders orders, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        if (await orders.FindAsync(id, member.Id, token) is not { } order)
            return Results.NotFound();

        return Results.Ok(new
        {
            order.Id, order.Number, IsYours = order.BuyerId == member.Id, order.Status, order.PlacedAtUtc,
            order.BusinessId, order.SellerRole, BuyerId = order.BuyerId == member.Id ? (Guid?)null : order.BuyerId,
            order.Seller, order.Buyer, order.DeliverTo, order.Reference, order.WishedOn, order.Term, order.PricesIncludeVat,
            order.Goods, order.DeliveryFee, order.Net, order.Vat, order.Total,
            Lines = order.Lines.OrderBy(line => line.Position)
                .Select(line => new { line.ProductId, line.Name, line.Sku, line.Unit, line.Quantity, line.UnitPrice, line.VatRate, line.Total }),
            Vats = order.Vats.OrderBy(vat => vat.Rate).Select(vat => new { vat.Rate, vat.Net, vat.Amount }),
            Invoice = new
            {
                order.Invoice.Number, order.Invoice.IssuedOn, order.Invoice.DueOn, order.Invoice.Status, order.Invoice.PaymentInstructions
            }
        });
    }

    private static async Task<IResult> DownloadInvoiceAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Orders orders, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        return await orders.FindAsync(id, member.Id, token) is { } order
            ? Results.File(InvoiceDocument.Create(order), InvoiceDocument.ContentType, InvoiceDocument.FileName(order))
            : Results.NotFound();
    }
}
