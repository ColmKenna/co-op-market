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
        exchanges.MapPut("/handover-plans/{planId:guid}", PlanHandoverAsync);
        exchanges.MapPost("/handover-plans/{planId:guid}/acceptance", AcceptPlanAsync);
        exchanges.MapPost("/closing", CloseAsync);
    }

    private static Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, Reviews reviews, Claims claims, IMemberDirectory members, TimeProvider clock,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) => Results.Ok(await BuildExchangeResponseAsync(
                exchange, member, conversations, reviews, claims, members, clock, cancellationToken)),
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

    private static Task<IResult> PlanHandoverAsync(
        Guid id, Guid planId, HandoverPlanRequest form, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members,
        TimeProvider clock, CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (_, member) =>
            {
                var errors = new Dictionary<string, string[]>();
                if (!Enum.TryParse(form.Method, ignoreCase: true, out HandoverMethod method) || !Enum.IsDefined(method))
                    errors["method"] = ["Choose how it is handed over."];
                if (!DateRangeParser.TryParseWithinOneYear(form.Day, Ireland.Today(clock), out DateOnly day))
                    errors["day"] = [DateRangeParser.WithinOneYearError];
                if (!TimeOnly.TryParseExact(form.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time))
                    errors["time"] = ["Choose a time."];
                string place = form.Place?.Trim() ?? "";
                if (place.Length is 0 or > HandoverPlan.PlaceMaxLength)
                    errors["place"] = [$"Say where, in up to {HandoverPlan.PlaceMaxLength} characters."];
                if (errors.Count > 0)
                    return Results.ValidationProblem(errors);

                return Answer(await conversations.PlanHandoverAsync(
                    id, new HandoverPlan { Id = planId, AuthorId = member.Id, Method = method, Day = day, Time = time, Place = place },
                    cancellationToken));
            },
            cancellationToken);

    private static Task<IResult> AcceptPlanAsync(
        Guid id, Guid planId, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (_, member) => Answer(await conversations.AcceptPlanAsync(id, planId, member.Id, cancellationToken)),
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

    private static async Task<ExchangeResponse> BuildExchangeResponseAsync(
        Exchange exchange, MemberSummary member, Conversations conversations, Reviews reviews, Claims claims,
        IMemberDirectory members, TimeProvider clock, CancellationToken cancellationToken)
    {
        DateOnly today = Ireland.Today(clock);
        Guid otherMemberId = exchange.Request.OtherMember(member.Id);
        bool isOwner = member.Id == exchange.Request.SharerId;
        Task<MemberSummary?> otherMemberTask = exchange.Status == ExchangeStatus.OnLoan || (isOwner && !member.IsSuspended)
            ? members.FindAsync(otherMemberId, cancellationToken)
            : Task.FromResult<MemberSummary?>(null);
        Task<(
            List<ExchangeMessage> Messages,
            List<Review> Written,
            List<Claim> Raised,
            ILookup<Guid, Guid> Photos,
            TermsResponse? Agreed,
            TermsResponse? Proposed)> detailsTask = LoadDetailsAsync();
        await Task.WhenAll(detailsTask, otherMemberTask);

        (List<ExchangeMessage> messages, List<Review> written, List<Claim> raised, ILookup<Guid, Guid> photos,
            TermsResponse? agreed, TermsResponse? proposed) = await detailsTask;
        MemberSummary? otherMember = await otherMemberTask;

        bool isOtherSuspended = exchange.Status == ExchangeStatus.OnLoan && otherMember is { IsSuspended: true };
        IReadOnlyList<ClaimKind> possibleClaims =
            isOwner && !member.IsSuspended && otherMember is not null
                ? claims.FindPossible(exchange, raised)
                : [];

        return new ExchangeResponse(
            exchange.Status, agreed, exchange.AgreedAtUtc, proposed,
            exchange.ClosedById is { } closer ? closer == member.Id : null, exchange.ClosedAtUtc, exchange.CloseReason,
            exchange.ConfirmedAtUtc(member.Id) is not null, exchange.ConfirmedAtUtc(otherMemberId) is not null,
            exchange.Status == ExchangeStatus.Agreed && !(agreed?.ReturnBy < today),
            exchange.DueOn, exchange.IsOverdue(today), exchange.ReturnedAtUtc, exchange.WasMemberUnavailable, isOtherSuspended,
            DescribeReview(written, member.Id, isYours: true), DescribeReview(written, member.Id, isYours: false),
            [.. messages.Select(message => MapMessage(message, member.Id))],
            [.. raised.Select(claim => ClaimResponse.From(claim, exchange.Request, member.Id, memberName: null, photos))],
            possibleClaims, isOwner && Claims.CanGiveUp(exchange, raised), exchange.AskedDueOn,
            MapHandoverPlan(exchange.HandoverPlan, member.Id));

        async Task<(
            List<ExchangeMessage> Messages,
            List<Review> Written,
            List<Claim> Raised,
            ILookup<Guid, Guid> Photos,
            TermsResponse? Agreed,
            TermsResponse? Proposed)> LoadDetailsAsync()
        {
            List<ExchangeMessage> loadedMessages = await conversations.FindMessagesAsync(exchange.Id, cancellationToken);
            List<Review> loadedWritten = await reviews.FindForExchangeAsync(exchange.Id, cancellationToken);
            List<Claim> loadedRaised = await claims.FindForExchangeAsync(exchange.Id, cancellationToken);
            ILookup<Guid, Guid> loadedPhotos = await claims.FindPhotoIdsAsync(loadedRaised, cancellationToken);
            TermsResponse? loadedAgreed = await FindTermsAsync(exchange.AgreedId, member.Id, loadedMessages, conversations, cancellationToken);
            TermsResponse? loadedProposed = await FindTermsAsync(exchange.ProposalId, member.Id, loadedMessages, conversations, cancellationToken);
            return (loadedMessages, loadedWritten, loadedRaised, loadedPhotos, loadedAgreed, loadedProposed);
        }
    }

    private static HandoverPlanResponse? MapHandoverPlan(HandoverPlan? plan, Guid memberId) =>
        plan is not null
            ? new HandoverPlanResponse(plan.Id, plan.AuthorId == memberId, plan.Method, plan.Day, plan.Time, plan.Place, plan.IsAgreed)
            : null;

    private static MessageResponse MapMessage(ExchangeMessage message, Guid memberId) =>
        message.IsDeleted
            ? new MessageResponse(message.Id, false, "", null, null, message.SentAtUtc, true)
            : new MessageResponse(
                message.Id, message.AuthorId == memberId, message.Text, message.InReturn, message.ReturnBy,
                message.SentAtUtc, false);

    private static ReviewResponse? DescribeReview(List<Review> written, Guid memberId, bool isYours) =>
        written.Find(review => review.AuthorId == memberId == isYours) is { } review
            ? ReviewResponse.From(review, authorName: null)
            : null;

    private static async Task<TermsResponse?> FindTermsAsync(
        Guid? messageId, Guid memberId, List<ExchangeMessage> messages, Conversations conversations,
        CancellationToken cancellationToken) =>
        messageId is not null &&
        (messages.Find(message => message.Id == messageId) ??
         await conversations.FindMessageAsync(messageId, cancellationToken)) is { } message
            ? new TermsResponse(message.Id, message.AuthorId == memberId, message.InReturn!, message.ReturnBy)
            : null;

    internal static IResult Answer(bool isDone) => isDone ? Results.NoContent() : Results.Conflict();
}
