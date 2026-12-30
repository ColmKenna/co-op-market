using System.Globalization;
using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;
using Claim = CoopMarket.Api.Modules.Exchanges.Data.Claim;
using CoopMarket.Api.Validation;
using Microsoft.Extensions.Options;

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
        exchanges.MapPost("/payment", PayAsync);
        // Someone can be suspended while they pay. This only records what the payment service confirms.
        exchanges.MapPost("/payment/check", CheckPaymentAsync).AllowWhileSuspended();
        exchanges.MapPost("/payment/expire", ExpireCheckoutAsync);
    }

    private static Task<IResult> PayAsync(
        Guid id, CheckoutRequest form, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members,
        SharingPayments payments, CancellationToken token) =>
        AsPartyAsync(id, user, conversations, members,
            (exchange, member) => exchange.Request.SeekerId == member.Id
                ? payments.StartAsync(exchange, form.TermsId, token)
                : Task.FromResult(Results.Forbid()), token);

    private static Task<IResult> CheckPaymentAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members, SharingPayments payments,
        CancellationToken token) =>
        AsPartyAsync(id, user, conversations, members,
            (exchange, _) => payments.RefreshAsync(exchange, expire: false, token), token);

    private static Task<IResult> ExpireCheckoutAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members, SharingPayments payments,
        CancellationToken token) =>
        AsPartyAsync(id, user, conversations, members,
            (exchange, member) => exchange.Request.SeekerId == member.Id
                ? payments.RefreshAsync(exchange, expire: true, token)
                : Task.FromResult(Results.Forbid()), token);

    private static Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, Reviews reviews, Claims claims, IMemberDirectory members, TimeProvider clock,
        ISharingCheckout checkout, Payouts payouts, IOptions<SharingPaymentOptions> options, CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) => Results.Ok(await BuildExchangeResponseAsync(
                exchange, member, conversations, reviews, claims, payouts, members, clock, checkout.IsConfigured,
                options.Value.CommissionPercent, cancellationToken)),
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

                return ApiResults.NoContentOrConflict(await conversations.SendAsync(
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
        ISharingCheckout checkout, IOptions<SharingPaymentOptions> options, TimeProvider clock, CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                string inReturn = form.InReturn?.Trim() ?? "";
                DateOnly? returnBy = null;
                var errors = new Dictionary<string, string[]>();
                int? amountCents = null;
                if (!string.IsNullOrWhiteSpace(form.Amount))
                {
                    if (!checkout.IsConfigured)
                        errors["amount"] = ["Payments are unavailable. Leave the amount blank or try again later."];
                    else if (ParseAmount(form.Amount) is { } cents)
                        amountCents = cents;
                    else
                        errors["amount"] = ["Enter an amount such as 12.50, from 0.50 to 999999.99, or leave it blank."];
                }
                if (exchange.Payment is { PaidAtUtc: not null } paid && paid.GrossCents != amountCents)
                    errors["amount"] = ["This is already paid, so the amount can't change."];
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

                // An amount that they agreed before keeps its commission, because it may be paid already.
                int? platformShareCents =
                    amountCents is not { } gross ? null :
                    exchange.Payment is { } agreed && agreed.GrossCents == gross ? agreed.PlatformShareCents :
                    options.Value.CommissionOf(gross);
                return ApiResults.NoContentOrConflict(await conversations.SendAsync(
                    new ExchangeMessage
                    {
                        Id = messageId,
                        ExchangeId = id,
                        AuthorId = member.Id,
                        SentAtUtc = clock.GetUtcNow(),
                        Text = "",
                        InReturn = inReturn,
                        AmountCents = amountCents,
                        PlatformShareCents = platformShareCents,
                        ReturnBy = returnBy
                    },
                    cancellationToken));
            },
            cancellationToken);

    internal static int? ParseAmount(string input)
    {
        string value = input.Trim();
        if (value.Length > 9 || !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount)
            || amount is < 0.50m or > 999999.99m || amount.Scale > 2)
            return null;
        return (int)(amount * 100);
    }

    private static Task<IResult> AgreeAsync(
        Guid id, Guid messageId, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members, TimeProvider clock,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (_, member) =>
                ApiResults.NoContentOrConflict(await conversations.AgreeAsync(id, messageId, member.Id, Ireland.Today(clock), cancellationToken)),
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

                return ApiResults.NoContentOrConflict(await conversations.PlanHandoverAsync(
                    id, new HandoverPlan { Id = planId, AuthorId = member.Id, Method = method, Day = day, Time = time, Place = place },
                    cancellationToken));
            },
            cancellationToken);

    private static Task<IResult> AcceptPlanAsync(
        Guid id, Guid planId, ClaimsPrincipal user, Conversations conversations, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, conversations, members,
            async (_, member) => ApiResults.NoContentOrConflict(await conversations.AcceptPlanAsync(id, planId, member.Id, cancellationToken)),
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

                return ApiResults.NoContentOrConflict(await conversations.CloseAsync(id, member.Id, reason == "" ? null : reason, cancellationToken));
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
        Exchange exchange, MemberSummary member, Conversations conversations, Reviews reviews, Claims claims, Payouts payouts,
        IMemberDirectory members, TimeProvider clock, bool paymentsEnabled, decimal commissionPercent, CancellationToken cancellationToken)
    {
        DateOnly today = Ireland.Today(clock);
        Guid otherMemberId = exchange.Request.OtherMember(member.Id);
        bool isOwner = member.Id == exchange.Request.SharerId;
        Task<MemberSummary?> otherMemberTask = exchange.Status == ExchangeStatus.OnLoan || (isOwner && !member.IsSuspended)
            ? members.FindAsync(otherMemberId, cancellationToken)
            : Task.FromResult<MemberSummary?>(null);
        Task<ExchangeDetails> detailsTask = LoadDetailsAsync(exchange, member.Id, conversations, reviews, claims, cancellationToken);
        await Task.WhenAll(detailsTask, otherMemberTask);

        (List<ExchangeMessage> messages, List<Review> written, List<Claim> raised, ILookup<Guid, Guid> photos,
            TermsResponse? agreed, TermsResponse? proposed) = await detailsTask;
        MemberSummary? otherMember = await otherMemberTask;
        bool isOtherSuspended = exchange.Status == ExchangeStatus.OnLoan && otherMember is { IsSuspended: true };
        // Only while the owner still has money to get from this.
        PayoutStatus? payoutStatus =
            isOwner && paymentsEnabled && exchange.Status is not (ExchangeStatus.Cancelled or ExchangeStatus.Abandoned) &&
            (exchange.Payment is { TransferId: null, ShareCents: not 0 } || (exchange.Payment is null && proposed is { AmountCents: not null }))
                ? await payouts.GetStatusAsync(member.Id, cancellationToken)
                : null;
        IReadOnlyList<ClaimKind> possibleClaims =
            isOwner && !member.IsSuspended && otherMember is not null ? claims.FindPossible(exchange, raised) : [];

        return new ExchangeResponse(
            exchange.Status, agreed, exchange.AgreedAtUtc, proposed,
            exchange.ClosedById is { } closer ? closer == member.Id : null, exchange.ClosedAtUtc, exchange.CloseReason,
            exchange.ConfirmedAtUtc(member.Id) is not null, exchange.ConfirmedAtUtc(otherMemberId) is not null,
            exchange.Status == ExchangeStatus.Agreed && !exchange.AwaitingPayment && !(agreed?.ReturnBy < today),
            exchange.DueOn, exchange.IsOverdue(today), exchange.ReturnedAtUtc, exchange.WasMemberUnavailable, isOtherSuspended,
            DescribeReview(written, member.Id, isYours: true), DescribeReview(written, member.Id, isYours: false),
            [.. messages.Select(message => MapMessage(message, member.Id))],
            [.. raised.Select(claim => ClaimResponse.From(claim, exchange.Request, member.Id, memberName: null, photos))],
            possibleClaims, isOwner && Claims.CanGiveUp(exchange, raised), exchange.AskedDueOn,
            MapHandoverPlan(exchange.HandoverPlan, member.Id), PaymentResponse.From(exchange), paymentsEnabled,
            commissionPercent, payoutStatus);
    }

    private sealed record ExchangeDetails(
        List<ExchangeMessage> Messages, List<Review> Written, List<Claim> Raised, ILookup<Guid, Guid> Photos,
        TermsResponse? Agreed, TermsResponse? Proposed);

    /// <summary>One query after the other, because they share a database context.</summary>
    private static async Task<ExchangeDetails> LoadDetailsAsync(
        Exchange exchange, Guid memberId, Conversations conversations, Reviews reviews, Claims claims,
        CancellationToken cancellationToken)
    {
        List<ExchangeMessage> messages = await conversations.FindMessagesAsync(exchange.Id, cancellationToken);
        List<Review> written = await reviews.FindForExchangeAsync(exchange.Id, cancellationToken);
        List<Claim> raised = await claims.FindForExchangeAsync(exchange.Id, cancellationToken);
        return new ExchangeDetails(
            messages, written, raised, await claims.FindPhotoIdsAsync(raised, cancellationToken),
            await FindTermsAsync(exchange.AgreedId, memberId, messages, conversations, cancellationToken),
            await FindTermsAsync(exchange.ProposalId, memberId, messages, conversations, cancellationToken));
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
                message.SentAtUtc, false, message.AmountCents);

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
            ? new TermsResponse(
                message.Id, message.AuthorId == memberId, message.InReturn!, message.ReturnBy, message.AmountCents,
                message.AmountCents - (message.PlatformShareCents ?? 0))
            : null;
}
