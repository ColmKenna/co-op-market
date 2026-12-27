using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Validation;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Handover, return, and due-date endpoints for exchanges that become loans.</summary>
internal static class LoanEndpoints
{
    public static void MapLoanEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder exchanges = app.MapGroup("/api/v1/exchanges/{id:guid}")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);

        exchanges.MapPut("/handover", ConfirmHandoverAsync);
        exchanges.MapDelete("/handover", TakeBackHandoverAsync);
        exchanges.MapPost("/return", ReturnAsync).AllowWhileSuspended();
        exchanges.MapPut("/due-date", ExtendAsync).AllowWhileSuspended();
        exchanges.MapPut("/more-time", AskForTimeAsync).AllowWhileSuspended();
        exchanges.MapPost("/more-time/refusal", DeclineTimeAsync).AllowWhileSuspended();

        app.MapGet("/api/v1/loans", GetBorrowedAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);
    }

    private static Task<IResult> ConfirmHandoverAsync(
        Guid id, HandoverRequest form, ClaimsPrincipal user, Conversations conversations, Loans loans, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ConversationEndpoints.AsPartyAsync(
            id, user, conversations, members,
            async (_, member) => ApiResults.NoContentOrConflict(await loans.ConfirmHandoverAsync(id, form.TermsId, member.Id, cancellationToken)),
            cancellationToken);

    private static Task<IResult> TakeBackHandoverAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, Loans loans, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ConversationEndpoints.AsPartyAsync(
            id, user, conversations, members,
            async (_, member) => ApiResults.NoContentOrConflict(await loans.TakeBackHandoverAsync(id, member.Id, cancellationToken)),
            cancellationToken);

    /// <summary>What the member has borrowed, soonest due first.</summary>
    private static async Task<IResult> GetBorrowedAsync(
        ClaimsPrincipal user, Loans loans, IMemberDirectory members, CancellationToken cancellationToken)
    {
        // Someone who has just joined may have no profile yet, and so no loans.
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Ok(Array.Empty<LoanResponse>());

        List<Exchange> borrowed = await loans.FindBorrowedAsync(member.Id, cancellationToken);
        Dictionary<Guid, string> names = await members.FindNamesAsync(
            [.. borrowed.Select(loan => loan.Request.SharerId).Distinct()], cancellationToken);
        DateOnly today = loans.Today;
        return Results.Ok(borrowed.Select(loan => new LoanResponse(
            loan.Id, loan.Request.ListingTitle, names.GetValueOrDefault(loan.Request.SharerId), loan.DueOn!.Value,
            loan.IsOverdue(today))));
    }

    /// <summary>Confirms that a lent item is back. Only its owner may.</summary>
    private static Task<IResult> ReturnAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, Loans loans, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ConversationEndpoints.AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) => member.Id == exchange.Request.SharerId
                ? ApiResults.NoContentOrConflict(await loans.ReturnAsync(id, cancellationToken))
                : Results.Forbid(),
            cancellationToken);

    /// <summary>Gives the borrower more time. Only the item's owner may.</summary>
    private static Task<IResult> ExtendAsync(
        Guid id, ExtensionRequest form, ClaimsPrincipal user, Conversations conversations, Loans loans, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ConversationEndpoints.AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                if (member.Id != exchange.Request.SharerId)
                    return Results.Forbid();

                return FindLaterDate(form, exchange, loans.Today) is { } due
                    ? ApiResults.NoContentOrConflict(await loans.ExtendAsync(id, due, cancellationToken))
                    : AskForLaterDate();
            },
            cancellationToken);

    /// <summary>Asks the owner for more time. Only the borrower may.</summary>
    private static Task<IResult> AskForTimeAsync(
        Guid id, ExtensionRequest form, ClaimsPrincipal user, Conversations conversations, Loans loans, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ConversationEndpoints.AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                if (member.Id != exchange.Request.SeekerId)
                    return Results.Forbid();

                return FindLaterDate(form, exchange, loans.Today) is { } due && due != exchange.DueOn
                    ? ApiResults.NoContentOrConflict(await loans.AskForTimeAsync(id, due, cancellationToken))
                    : AskForLaterDate();
            },
            cancellationToken);

    /// <summary>Says no to the day that the borrower asked for. Only the item's owner may. They say yes by choosing it as the due date.</summary>
    private static Task<IResult> DeclineTimeAsync(
        Guid id, ExtensionRequest form, ClaimsPrincipal user, Conversations conversations, Loans loans, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ConversationEndpoints.AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                if (member.Id != exchange.Request.SharerId)
                    return Results.Forbid();

                return DateRangeParser.TryParseIsoDate(form.DueOn, out DateOnly due)
                    ? ApiResults.NoContentOrConflict(await loans.DeclineTimeAsync(id, due, cancellationToken))
                    : AskForLaterDate();
            },
            cancellationToken);

    private static DateOnly? FindLaterDate(ExtensionRequest form, Exchange exchange, DateOnly today) =>
        DateRangeParser.TryParseWithinOneYear(form.DueOn, today, out DateOnly due) && !(due < exchange.DueOn) ? due : null;

    private static IResult AskForLaterDate() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["dueOn"] = ["Choose a later date, up to a year from now."] });
}
