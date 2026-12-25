using System.Globalization;
using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;
using Claim = CoopMarket.Api.Modules.Exchanges.Data.Claim;
using CoopMarket.Api.Validation;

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
        exchanges.MapPut("/messages/{messageId:guid}", SendMessageAsync).AllowWhileSuspended();
        exchanges.MapPut("/proposals/{messageId:guid}", ProposeAsync);
        exchanges.MapPost("/proposals/{messageId:guid}/acceptance", AgreeAsync);
        exchanges.MapPost("/closing", CloseAsync);
        exchanges.MapPut("/handover", ConfirmHandoverAsync);
        exchanges.MapDelete("/handover", TakeBackHandoverAsync);
        exchanges.MapPost("/return", ReturnAsync).AllowWhileSuspended();
        exchanges.MapPut("/due-date", ExtendAsync).AllowWhileSuspended();

        app.MapGet("/api/v1/loans", GetBorrowedAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);
    }

    private static Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, Reviews reviews, Claims claims, IMemberDirectory members, TimeProvider clock,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                DateOnly today = Ireland.Today(clock);
                List<ExchangeMessage> messages = await conversations.FindMessagesAsync(id, cancellationToken);
                List<Review> written = await reviews.FindForExchangeAsync(id, cancellationToken);
                List<Claim> raised = await claims.FindForExchangeAsync(id, cancellationToken);
                ILookup<Guid, Guid> photos = await claims.FindPhotoIdsAsync(raised, cancellationToken);
                TermsResponse? agreed = await TermsAsync(exchange.AgreedId);
                return Results.Ok(new ExchangeResponse(
                    exchange.Status,
                    agreed, exchange.AgreedAtUtc,
                    await TermsAsync(exchange.ProposalId),
                    exchange.ClosedById is { } closer ? closer == member.Id : null, exchange.ClosedAtUtc, exchange.CloseReason,
                    exchange.ConfirmedAtUtc(member.Id) is not null,
                    exchange.ConfirmedAtUtc(exchange.Request.OtherMember(member.Id)) is not null,
                    exchange.Status == ExchangeStatus.Agreed && !(agreed?.ReturnBy < today),
                    exchange.DueOn, exchange.IsOverdue(today), exchange.ReturnedAtUtc,
                    exchange.WasMemberUnavailable,
                    exchange.Status == ExchangeStatus.OnLoan &&
                    await members.FindAsync(exchange.Request.OtherMember(member.Id), cancellationToken) is { IsSuspended: true },
                    DescribeReview(isYours: true), DescribeReview(isYours: false),
                    [
                        .. messages.Select(message => message.IsDeleted
                            ? new MessageResponse(message.Id, false, "", null, null, message.SentAtUtc, true)
                            : new MessageResponse(
                                message.Id, message.AuthorId == member.Id, message.Text, message.InReturn, message.ReturnBy,
                                message.SentAtUtc, false))
                    ],
                    [.. raised.Select(claim => ClaimResponse.From(claim, exchange.Request, member.Id, memberName: null, photos))],
                    member.Id == exchange.Request.SharerId && !member.IsSuspended &&
                    await members.FindAsync(exchange.Request.SeekerId, cancellationToken) is not null
                        ? claims.FindPossible(exchange, raised)
                        : [],
                    member.Id == exchange.Request.SharerId && Claims.CanGiveUp(exchange, raised)));

                ReviewResponse? DescribeReview(bool isYours) =>
                    written.Find(review => review.AuthorId == member.Id == isYours) is { } review
                        ? ReviewResponse.From(review, authorName: null)
                        : null;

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
            async (exchange, member) =>
            {
                // A suspended member can only arrange how an item gets back to its owner, or settle a claim.
                if (member.IsSuspended && exchange.Status != ExchangeStatus.OnLoan && exchange.OpenClaimId is null)
                    return Results.Forbid();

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
                    if (DateRangeParser.TryParseWithinOneYear(form.ReturnBy, today, out DateOnly date))
                        returnBy = date;
                    else
                        errors["returnBy"] = [DateRangeParser.WithinOneYearError];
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

    private static Task<IResult> ConfirmHandoverAsync(
        Guid id, HandoverRequest form, ClaimsPrincipal user, Conversations conversations, Loans loans, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (_, member) => Answer(await loans.ConfirmHandoverAsync(id, form.TermsId, member.Id, cancellationToken)),
            cancellationToken);

    private static Task<IResult> TakeBackHandoverAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, Loans loans, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (_, member) => Answer(await loans.TakeBackHandoverAsync(id, member.Id, cancellationToken)),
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
        AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) => member.Id == exchange.Request.SharerId
                ? Answer(await loans.ReturnAsync(id, cancellationToken))
                : Results.Forbid(),
            cancellationToken);

    /// <summary>Gives the borrower more time. Only the item's owner may.</summary>
    private static Task<IResult> ExtendAsync(
        Guid id, ExtensionRequest form, ClaimsPrincipal user, Conversations conversations, Loans loans, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                if (member.Id != exchange.Request.SharerId)
                    return Results.Forbid();

                DateOnly today = loans.Today;
                if (!DateOnly.TryParseExact(form.DueOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly due) ||
                    due < today || due < exchange.DueOn || due > today.AddYears(1))
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["dueOn"] = ["Choose a later date, up to a year from now."]
                    });

                return Answer(await loans.ExtendAsync(id, due, cancellationToken));
            },
            cancellationToken);

    /// <summary>Does something for one of the two members of an exchange, and refuses anyone else.</summary>
    internal static async Task<IResult> AsPartyAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members,
        Func<Exchange, MemberSummary, Task<IResult>> action, CancellationToken cancellationToken)
    {
        Task<Exchange?> exchangeTask = conversations.FindAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(exchangeTask, memberTask);

        if (await exchangeTask is not { } exchange)
            return Results.NotFound();
        if (await memberTask is not { } member || !exchange.Request.IsParty(member.Id))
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

/// <param name="DueOn">The new last day of the loan, such as 2026-12-31.</param>
internal sealed record ExtensionRequest(string? DueOn);

/// <param name="TermsId">The agreed terms that the member saw when they confirmed.</param>
internal sealed record HandoverRequest(Guid TermsId);

/// <param name="Id">The request that led to the loan.</param>
/// <param name="ListingTitle">What is on loan.</param>
/// <param name="MemberName">Who lent it, or null when they left.</param>
/// <param name="DueOn">The last day of the loan.</param>
/// <param name="IsOverdue">Whether that day has passed.</param>
internal sealed record LoanResponse(Guid Id, string ListingTitle, string? MemberName, DateOnly DueOn, bool IsOverdue);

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
/// <param name="IsDeleted">Whether its author left, so that what it said is gone.</param>
internal sealed record MessageResponse(
    Guid Id, bool IsYours, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted);

/// <param name="Status">How the exchange stands.</param>
/// <param name="Agreed">The terms that apply, or null.</param>
/// <param name="AgreedAtUtc">When both had accepted them.</param>
/// <param name="Proposed">Terms that wait for an answer, or null. Until then, the agreed ones apply.</param>
/// <param name="ClosedByYou">Whether whoever asks ended the exchange, or null when it is open or the site ended it.</param>
/// <param name="ClosedAtUtc">When it ended.</param>
/// <param name="CloseReason">Why it ended, if the member said.</param>
/// <param name="YouConfirmed">Whether whoever asks said that it changed hands.</param>
/// <param name="OtherConfirmed">Whether the other member said so.</param>
/// <param name="CanConfirm">Whether they can say so. They can't once the agreed return date has passed.</param>
/// <param name="DueOn">The last day of the loan, once it changed hands.</param>
/// <param name="IsOverdue">Whether that day has passed.</param>
/// <param name="ReturnedAtUtc">When the owner confirmed that the item is back.</param>
/// <param name="WasMemberUnavailable">Whether it ended because one of the members was suspended.</param>
/// <param name="IsOtherSuspended">Whether the other member of a running loan is suspended now.</param>
/// <param name="YourReview">What whoever asks wrote about the other member, or null.</param>
/// <param name="TheirReview">What the other member wrote about them, or null.</param>
/// <param name="Messages">Oldest first.</param>
/// <param name="Claims">What the owner claimed about the loan, newest first.</param>
/// <param name="PossibleClaims">What whoever asks could claim now.</param>
/// <param name="CanGiveUp">Whether whoever asks may close the loan, because the item isn't coming back.</param>
internal sealed record ExchangeResponse(
    ExchangeStatus Status, TermsResponse? Agreed, DateTimeOffset? AgreedAtUtc, TermsResponse? Proposed, bool? ClosedByYou,
    DateTimeOffset? ClosedAtUtc, string? CloseReason, bool YouConfirmed, bool OtherConfirmed, bool CanConfirm,
    DateOnly? DueOn, bool IsOverdue, DateTimeOffset? ReturnedAtUtc, bool WasMemberUnavailable, bool IsOtherSuspended, ReviewResponse? YourReview, ReviewResponse? TheirReview,
    IReadOnlyList<MessageResponse> Messages, IReadOnlyList<ClaimResponse> Claims, IReadOnlyList<ClaimKind> PossibleClaims,
    bool CanGiveUp);
