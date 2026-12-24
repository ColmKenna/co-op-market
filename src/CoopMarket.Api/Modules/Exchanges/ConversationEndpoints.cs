using System.Globalization;
using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Only the two members of an exchange can see or change it. Anyone else is refused.</summary>
internal static class ConversationEndpoints
{
    public static void MapConversationEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder exchanges = app.MapGroup("/api/v1/exchanges/{id:guid}")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);

        exchanges.MapGet("/", GetAsync);
        exchanges.MapPut("/messages/{messageId:guid}", SendMessageAsync);
        exchanges.MapPut("/proposals/{messageId:guid}", ProposeAsync);
        exchanges.MapPost("/proposals/{messageId:guid}/acceptance", AgreeAsync);
        exchanges.MapPost("/closing", CloseAsync);
    }

    private static Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members, CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                List<ExchangeMessage> messages = await conversations.FindMessagesAsync(id, cancellationToken);
                return Results.Ok(new ExchangeResponse(
                    exchange.Status,
                    await TermsAsync(exchange.AgreedId), exchange.AgreedAtUtc,
                    await TermsAsync(exchange.ProposalId),
                    exchange.ClosedById is { } closer ? closer == member.Id : null, exchange.ClosedAtUtc, exchange.CloseReason,
                    [
                        .. messages.Select(message => new MessageResponse(
                            message.Id, message.AuthorId == member.Id, message.Text, message.InReturn, message.ReturnBy,
                            message.SentAtUtc))
                    ]));

                async Task<TermsResponse?> TermsAsync(Guid? messageId) =>
                    messageId is not null &&
                    (messages.Find(message => message.Id == messageId) ??
                     await conversations.FindMessageAsync(messageId, cancellationToken)) is { } message
                        ? new TermsResponse(message.Id, message.AuthorId == member.Id, message.InReturn!, message.ReturnBy)
                        : null;
            },
            cancellationToken);

    private static Task<IResult> SendMessageAsync(
        Guid id, Guid messageId, MessageRequest form, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members,
        TimeProvider clock, CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (_, member) =>
            {
                string text = form.Text?.Trim() ?? "";
                if (text.Length is 0 or > ExchangeMessage.TextMaxLength)
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["text"] = [$"Write a message of up to {ExchangeMessage.TextMaxLength} characters."]
                    });

                return Answer(await conversations.SendAsync(
                    new ExchangeMessage
                    {
                        Id = messageId,
                        ExchangeId = id,
                        AuthorId = member.Id,
                        SentAtUtc = clock.GetUtcNow(),
                        Text = text
                    },
                    cancellationToken));
            },
            cancellationToken);

    private static Task<IResult> ProposeAsync(
        Guid id, Guid messageId, ProposalRequest form, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members,
        TimeProvider clock, CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                string inReturn = form.InReturn?.Trim() ?? "";
                DateOnly? returnBy = null;
                var errors = new Dictionary<string, string[]>();
                if (inReturn.Length is 0 or > ExchangeMessage.InReturnMaxLength)
                    errors["inReturn"] = [$"Say what is given in return, or \"Nothing\", in up to {ExchangeMessage.InReturnMaxLength} characters."];
                if (exchange.Request.ListingKind == ListingKind.Item)
                {
                    DateOnly today = Ireland.Today(clock);
                    if (DateOnly.TryParseExact(form.ReturnBy, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date) &&
                        date >= today && date <= today.AddYears(1))
                        returnBy = date;
                    else
                        errors["returnBy"] = ["Choose a date from today to a year from now."];
                }

                if (errors.Count > 0)
                    return Results.ValidationProblem(errors);

                return Answer(await conversations.SendAsync(
                    new ExchangeMessage
                    {
                        Id = messageId,
                        ExchangeId = id,
                        AuthorId = member.Id,
                        SentAtUtc = clock.GetUtcNow(),
                        Text = "",
                        InReturn = inReturn,
                        ReturnBy = returnBy
                    },
                    cancellationToken));
            },
            cancellationToken);

    private static Task<IResult> AgreeAsync(
        Guid id, Guid messageId, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members, TimeProvider clock,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (_, member) =>
                Answer(await conversations.AgreeAsync(id, messageId, member.Id, Ireland.Today(clock), cancellationToken)),
            cancellationToken);

    private static Task<IResult> CloseAsync(
        Guid id, ClosingRequest form, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                string reason = form.Reason?.Trim() ?? "";
                if (reason.Length > Exchange.ReasonMaxLength || (reason == "" && exchange.Status == ExchangeStatus.Agreed))
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["reason"] = [$"Say why, in up to {Exchange.ReasonMaxLength} characters."]
                    });

                return Answer(await conversations.CloseAsync(id, member.Id, reason == "" ? null : reason, cancellationToken));
            },
            cancellationToken);

    private static async Task<IResult> AsPartyAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members,
        Func<Exchange, MemberSummary, Task<IResult>> action, CancellationToken cancellationToken)
    {
        if (await conversations.FindAsync(id, cancellationToken) is not { } exchange)
            return Results.NotFound();
        if (await members.FindAsync(user, cancellationToken) is not { } member || !exchange.Request.IsParty(member.Id))
            return Results.Forbid();

        return await action(exchange, member);
    }

    private static IResult Answer(bool isDone) => isDone ? Results.NoContent() : Results.Conflict();
}

internal sealed record MessageRequest(string? Text);

/// <param name="InReturn">What the seeker gives in return.</param>
/// <param name="ReturnBy">The day a lent item comes back, such as 2026-12-31. Ignored for produce.</param>
internal sealed record ProposalRequest(string? InReturn, string? ReturnBy);

/// <param name="Reason">Why. Needed once terms are agreed.</param>
internal sealed record ClosingRequest(string? Reason);

/// <param name="Id">The proposal, to accept it by.</param>
/// <param name="IsYours">Whether whoever asks proposed them.</param>
/// <param name="InReturn">What the seeker gives in return.</param>
/// <param name="ReturnBy">The day a lent item comes back, or null for produce.</param>
internal sealed record TermsResponse(Guid Id, bool IsYours, string InReturn, DateOnly? ReturnBy);

/// <param name="Id">The message.</param>
/// <param name="IsYours">Whether whoever asks wrote it.</param>
/// <param name="Text">What it says. Empty when it only proposes terms.</param>
/// <param name="InReturn">Part of the terms it proposes, or null when it proposes none.</param>
/// <param name="ReturnBy">Part of the terms it proposes.</param>
/// <param name="SentAtUtc">When it was sent.</param>
internal sealed record MessageResponse(
    Guid Id, bool IsYours, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc);

/// <param name="Status">How the exchange stands.</param>
/// <param name="Agreed">The terms that apply, or null.</param>
/// <param name="AgreedAtUtc">When both had accepted them.</param>
/// <param name="Proposed">Terms that wait for an answer, or null. Until then, the agreed ones apply.</param>
/// <param name="ClosedByYou">Whether whoever asks ended the exchange, or null when it is open.</param>
/// <param name="ClosedAtUtc">When it ended.</param>
/// <param name="CloseReason">Why it ended, if the member said.</param>
/// <param name="Messages">Oldest first.</param>
internal sealed record ExchangeResponse(
    ExchangeStatus Status, TermsResponse? Agreed, DateTimeOffset? AgreedAtUtc, TermsResponse? Proposed, bool? ClosedByYou,
    DateTimeOffset? ClosedAtUtc, string? CloseReason, IReadOnlyList<MessageResponse> Messages);
