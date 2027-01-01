using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;
using CoopMarket.Api.Validation;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

/// <param name="IsYours">Whether the member bought it. Otherwise they sold it.</param>
/// <param name="DueOn">Moved by the days that a dispute was open after it.</param>
/// <param name="OtherName">The seller for the buyer, and the buyer for the seller.</param>
internal sealed record OrderSummary(
    Guid Id, long Number, bool IsYours, string OtherName, decimal Total, DateTimeOffset PlacedAtUtc, OrderStatus Status,
    InvoiceStatus InvoiceStatus, DateOnly DueOn, bool IsDisputed, bool IsGroupPurchase = false,
    Guid? GroupOrderId = null, string? GroupName = null);

internal sealed record ConsolidatedMemberInvoice(
    Guid OrderId, long OrderNumber, int InvoiceNumber, string BuyerName, int Quantity,
    decimal Total, InvoiceStatus InvoiceStatus, DateOnly DueOn, decimal Balance);

internal sealed record ConsolidatedGroupOrder(
    Guid GroupOrderId, string GroupName, DateTimeOffset PlacedAtUtc, int TotalQuantity,
    decimal TotalValue, int InvoiceCount, ConsolidatedMemberInvoice[] MemberInvoices);

/// <summary>Shows orders to their buyer and their seller only, whichever role they act in, and also while they are suspended.</summary>
internal static class OrderEndpoints
{
    public static void MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/orders")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(OrderingModule.Name);
        group.MapGet("/", ListAsync);
        group.MapGet("/unfinished", FindUnfinishedAsync);
        group.MapGet("/sales", ShowSalesAsync).RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer);
        group.MapGet("/purchases", ShowPurchasesAsync).RequireCommerceRole(CommerceRole.Retailer);
        group.MapGet("/suggested-wholesalers", SuggestWholesalersAsync).RequireCommerceRole(CommerceRole.Retailer);
        group.MapGet("/customer-dashboard", ShowCustomerDashboardAsync).RequireCommerceRole(CommerceRole.Customer);
        group.MapGet("/customer-news", ShowNewsAsync).RequireCommerceRole(CommerceRole.Customer);
        group.MapGet("/checkouts/{id:guid}", FindCheckoutAsync);
        group.MapGet("/{id:guid}", ShowAsync);
        group.MapGet("/{id:guid}/invoice", DownloadInvoiceAsync);
        // A suspended seller still has to finish what was ordered before.
        group.MapPut("/{id:guid}/status", MoveAsync).AllowWhileSuspended();
    }

    private sealed record ListInput(
        bool? Received, string? Search, OrderStatus? Status, InvoiceStatus? Invoice, string? From, string? To, int? Page);

    private static async Task<IResult> ListAsync(
        [AsParameters] ListInput input,
        ClaimsPrincipal user, IMemberDirectory members, ICommerceDirectory commerce, OrderingDbContext db, Orders orders, CancellationToken token)
    {
        var (received, search, status, invoice, from, to, page) = input;
        Dictionary<string, string[]> errors = [];
        PageNumberValidation.AddErrorIfInvalid(page, errors);
        DateOnly? first = ParseDay("from", from), last = ParseDay("to", to);
        if (search?.Trim().Length > Business.NameMaxLength)
            errors["search"] = [$"Use at most {Business.NameMaxLength} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        var (found, hasMore, counts) = await orders.ListAsync(
            member.Id, new OrderFilter(received == true, ContactRules.Clean(search), status, invoice, first, last), page ?? 1, token);
        ConsolidatedGroupOrder[] groupOrders = [];
        if (received == true && await commerce.FindBusinessAsync(member.Id, token) is { } business)
        {
            var groupRows = await db.Orders.AsNoTracking()
                .Where(o => o.BusinessId == business.Id && o.GroupOrderId != null)
                .Select(o => new
                {
                    o.Id,
                    o.Number,
                    GroupOrderId = o.GroupOrderId!.Value,
                    GroupName = o.GroupName ?? "Buying group",
                    o.PlacedAtUtc,
                    BuyerName = o.Buyer.Name,
                    o.Total,
                    Quantity = o.Lines.Sum(l => l.Quantity),
                    InvoiceNumber = o.Invoice.Number,
                    InvoiceStatus = o.Invoice.Status,
                    DueOn = o.Invoice.LateAfter,
                    Balance = o.Invoice.Total - o.Invoice.Credited - o.Invoice.Paid
                })
                .ToArrayAsync(token);
            groupOrders =
            [
                .. groupRows
                    .GroupBy(r => r.GroupOrderId)
                    .Select(g => new ConsolidatedGroupOrder(
                        g.Key,
                        g.First().GroupName,
                        g.Min(r => r.PlacedAtUtc),
                        g.Sum(r => r.Quantity),
                        g.Sum(r => r.Total),
                        g.Count(),
                        [.. g.OrderBy(r => r.InvoiceNumber)
                            .Select(r => new ConsolidatedMemberInvoice(
                                r.Id, r.Number, r.InvoiceNumber, r.BuyerName, r.Quantity,
                                r.Total, r.InvoiceStatus, r.DueOn, r.Balance))]))
                    .OrderByDescending(g => g.PlacedAtUtc)
                    .ThenByDescending(g => g.GroupOrderId)
            ];
        }

        return Results.Ok(new
        {
            Orders = found, HasMore = hasMore,
            InvoiceCounts = Enum.GetValues<InvoiceStatus>()
                .Select(status => new { Status = status, Count = counts.GetValueOrDefault(status) }),
            GroupOrders = groupOrders
        });

        DateOnly? ParseDay(string key, string? value)
        {
            if (string.IsNullOrEmpty(value))
                return null;
            // The last days of the calendar have no next day.
            if (DateRangeParser.TryParseIsoDate(value, out DateOnly day) && day.Year is > 2000 and < 3000)
                return day;
            errors[key] = ["Enter a date."];
            return null;
        }
    }

    private static Task<IResult> ShowSalesAsync(
        HttpContext context, IMemberDirectory members, Dashboards dashboards, CancellationToken token) =>
        CartEndpoints.AsBuyerAsync(
            context, members, async (member, _) => Results.Ok(await dashboards.ShowSalesAsync(member, token)), token);

    private static Task<IResult> ShowPurchasesAsync(
        HttpContext context, IMemberDirectory members, Dashboards dashboards, CancellationToken token) =>
        CartEndpoints.AsBuyerAsync(
            context, members, async (member, _) => Results.Ok(await dashboards.ShowPurchasesAsync(member, token)), token);

    private static Task<IResult> SuggestWholesalersAsync(
        HttpContext context, IMemberDirectory members, Dashboards dashboards, CancellationToken token) =>
        CartEndpoints.AsBuyerAsync(
            context, members, async (member, role) => Results.Ok(await dashboards.SuggestWholesalersAsync(member, role, token)), token);

    private static async Task<IResult> ShowCustomerDashboardAsync(
        ClaimsPrincipal user, IMemberDirectory members, Dashboards dashboards, CancellationToken token) =>
        await members.FindAsync(user, token) is { } member
            ? Results.Ok(await dashboards.ShowCustomerAsync(member.Id, member.Area?.Name, token))
            : Results.Forbid();

    private static async Task<IResult> ShowNewsAsync(
        int? page, ClaimsPrincipal user, IMemberDirectory members, Dashboards dashboards, CancellationToken token)
    {
        if (PageNumberValidation.Validate(page) is { } error)
            return error;
        return await members.FindAsync(user, token) is { } member
            ? Results.Ok(await dashboards.ShowNewsAsync(member.Id, member.Area?.Name, page ?? 1, token))
            : Results.Forbid();
    }

    private static async Task<IResult> MoveAsync(
        Guid id, ProgressInput input, ClaimsPrincipal user, IMemberDirectory members, Fulfilment fulfilment, TimeProvider clock,
        CancellationToken token)
    {
        if (!Enum.IsDefined(input.Status))
            return Results.BadRequest();
        if (input.Validate(Ireland.Today(clock)) is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        return await fulfilment.MoveAsync(id, member.Id, input, token) switch
        {
            ProgressResult.NotFound => Results.NotFound(),
            var result => ApiResults.NoContentOrConflict(result == ProgressResult.Done)
        };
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
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Orders orders, Ratings ratings, TimeProvider clock,
        CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        if (await orders.FindAsync(id, member.Id, token) is not { } order)
            return Results.NotFound();

        bool isYours = order.BuyerId == member.Id;
        DateOnly today = Ireland.Today(clock);
        Rating? rating = await ratings.FindOwnAsync(order.Id, isByBuyer: isYours, token);
        RatingSummary? buyerRating = isYours ? null : await ratings.SummarizeBuyerAsync(order.BuyerId, token);
        return Results.Ok(Describe(order, isYours, today, rating, buyerRating, clock.GetUtcNow() - Payments.TimeToUndo));
    }

    private static object Describe(Order order, bool isYours, DateOnly today, Rating? rating, RatingSummary? buyerRating,
        DateTimeOffset undoableSince)
    {
        bool hasOtherLeft = (isYours ? order.SellerLeftAtUtc : order.BuyerLeftAtUtc) is not null;
        return new
        {
            order.Id, order.Number, IsYours = isYours, order.Status, order.PlacedAtUtc,
            order.IsGroupPurchase, order.GroupOrderId, order.GroupName,
            order.BusinessId, order.SellerRole, BuyerId = isYours ? (Guid?)null : order.BuyerId,
            order.Seller, order.Buyer, order.DeliverTo, order.Reference, order.WishedOn, order.Term, order.PricesIncludeVat,
            order.Goods, order.DeliveryFee, order.Net, order.Vat, order.Total,
            Lines = order.Lines.OrderBy(line => line.Position)
                .Select(line => new
                {
                    line.Position, line.IsFinalSale, IsWithdrawn = line.WithdrawalId is not null, line.CanWithdraw, line.ProductId, line.Name, line.Sku, line.Unit, line.Quantity, line.UnitPrice, line.VatRate, line.Total
                }),
            CanConfirm = isYours && order.CanConfirm, CanDispute = isYours && order.CanDispute,
            CanWithdraw = isYours && order.CanWithdraw(today),
            order.RateUntil, CanRate = rating is null && !hasOtherLeft && order.RateUntil >= today, BuyerRating = buyerRating,
            Rating = rating is null ? null : new { rating.Stars, rating.Text, rating.Topics, IsRemoved = rating.RemovedAtUtc is not null },
            order.DeliveredOn, AnswerUntil = order.DeliveredOn?.AddDays(Order.DaysAfterDelivery),
            Withdrawals = order.Withdrawals.OrderBy(withdrawal => withdrawal.AtUtc).Select(withdrawal => new
            {
                withdrawal.AtUtc, SettleBy = Ireland.Day(withdrawal.AtUtc).AddDays(Withdrawal.DaysToSettle)
            }),
            Dispute = order.Dispute is not { } dispute ? null : new
            {
                dispute.OpenedAtUtc, dispute.ClosedAtUtc, dispute.IsClosedByBuyer,
                ClosesOn = Ireland.Day(dispute.LastMessageAtUtc).AddDays(Aftercare.DaysOfSilence),
                Messages = dispute.Messages.OrderBy(message => message.SentAtUtc).ThenBy(message => message.Id)
                    .Select(message => new { IsYours = message.IsFromBuyer == isYours, message.Text, message.SentAtUtc })
            },
            order.ExpectedOn, order.Courier, order.Tracking, order.CancelReason,
            Steps = order.Steps.OrderBy(step => step.AtUtc).ThenBy(step => step.Status).Select(step => new { step.Status, step.AtUtc }),
            Vats = order.Vats.OrderBy(vat => vat.Rate).Select(vat => new { vat.Rate, vat.Net, vat.Amount }),
            Invoice = new
            {
                order.Invoice.Number, order.Invoice.IssuedOn, order.Invoice.DueOn, order.Invoice.Status, order.Invoice.PaymentInstructions,
                order.Invoice.IsDisputed, order.Invoice.Paid, order.Invoice.Credited, order.Invoice.Balance
            },
            Payments = order.Payments.OrderBy(payment => payment.RecordedAtUtc).Select(payment => new
            {
                payment.Id, payment.Amount, payment.PaidOn, payment.Method, payment.Reference, Notes = isYours ? null : payment.Notes,
                payment.RecordedAtUtc, payment.UndoneAtUtc, payment.UndoReason,
                CanUndo = !isYours && payment.UndoneAtUtc is null && payment.RecordedAtUtc >= undoableSince
            }),
            CreditNotes = order.CreditNotes.OrderBy(note => note.Number)
                .Select(note => new { note.Id, note.Number, note.IssuedOn, note.Total, note.Reason })
        };
    }

    private static async Task<IResult> DownloadInvoiceAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Orders orders, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        return await orders.FindDocumentAsync(id, member.Id, null, token) is { } order
            ? Results.File(InvoiceDocument.Create(order), InvoiceDocument.ContentType, InvoiceDocument.FileName(order))
            : Results.NotFound();
    }
}
