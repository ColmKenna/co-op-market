using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Sellers record what was paid and give credit notes, also while they are suspended.</summary>
internal static class PaymentEndpoints
{
    public static void MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/orders/{id:guid}")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(OrderingModule.Name);
        group.MapPut("/payments/{paymentId:guid}", RecordAsync).AllowWhileSuspended();
        group.MapPost("/payments/{paymentId:guid}/undoing", UndoAsync).AllowWhileSuspended();
        group.MapPut("/credit-notes/{noteId:guid}", CreditAsync).AllowWhileSuspended();
        group.MapGet("/credit-notes/{noteId:guid}", DownloadAsync);
    }

    private static async Task<IResult> RecordAsync(
        Guid id, Guid paymentId, PaymentInput input, ClaimsPrincipal user, IMemberDirectory members, Payments payments,
        TimeProvider clock, CancellationToken token)
    {
        if (!Enum.IsDefined(input.Method))
            return Results.BadRequest();
        if (input.Validate(Ireland.Today(clock)) is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        return Answer(
            await payments.RecordAsync(id, paymentId, member.Id, input, token), "amount", "That is more than what is left to pay.");
    }

    private static async Task<IResult> UndoAsync(
        Guid id, Guid paymentId, UndoInput input, ClaimsPrincipal user, IMemberDirectory members, Payments payments,
        CancellationToken token)
    {
        if (input.Validate() is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        return Answer(await payments.UndoAsync(id, paymentId, member.Id, input, token));
    }

    private static async Task<IResult> CreditAsync(
        Guid id, Guid noteId, CreditNoteInput input, ClaimsPrincipal user, IMemberDirectory members, Payments payments,
        CancellationToken token)
    {
        if (input.Validate() is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        return Answer(
            await payments.CreditAsync(id, noteId, member.Id, input, token), "creditAmount", "That is more than what is left of the invoice.");
    }

    private static async Task<IResult> DownloadAsync(
        Guid id, Guid noteId, ClaimsPrincipal user, IMemberDirectory members, Orders orders, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        return await orders.FindDocumentAsync(id, member.Id, noteId, token) is { } order &&
               order.CreditNotes.SingleOrDefault(note => note.Id == noteId) is { } found
            ? Results.File(CreditNoteDocument.Create(order, found), InvoiceDocument.ContentType, CreditNoteDocument.FileName(found))
            : Results.NotFound();
    }

    private static IResult Answer(SettlementResult result, string field = "", string tooMuch = "") => result switch
    {
        SettlementResult.NotFound => Results.NotFound(),
        SettlementResult.TooMuch => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [tooMuch] }),
        _ => ApiResults.NoContentOrConflict(result == SettlementResult.Done)
    };
}
