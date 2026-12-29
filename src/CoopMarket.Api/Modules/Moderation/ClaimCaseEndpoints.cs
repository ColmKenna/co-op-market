using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Pagination;
using Claim = CoopMarket.Api.Modules.Exchanges.Data.Claim;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>Claims that two members couldn't settle, for moderators. Nobody can handle a claim that they are part of.</summary>
internal static class ClaimCaseEndpoints
{
    public static void MapClaimCaseEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder claims = app.MapGroup("/api/v1/moderation/claims")
            .RequireAuthorization(CoopMarketAuthPolicies.ModeratorPolicy)
            .WithTags(ModerationModule.Name);
        claims.MapGet("/", GetQueueAsync);
        claims.MapGet("/{id:guid}", GetAsync);
        claims.MapGet("/{id:guid}/photos/{photoId:guid}", GetPhotoAsync);
        claims.MapPost("/{id:guid}/conversation", OpenConversationAsync);
        claims.MapPut("/{id:guid}/questions/{questionId:guid}", AskAsync);
        claims.MapPost("/{id:guid}/decision", DecideAsync);
    }

    private static async Task<IResult> GetQueueAsync(
        bool? closed, int? page, ClaimsPrincipal user, IClaimDesk desk, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;

        (IReadOnlyList<ClaimFile> found, bool hasMore) = await desk.FindAsync(
            closed == true, (await members.FindAsync(user, cancellationToken))?.Id, page ?? 1, cancellationToken);
        Dictionary<Guid, string> names = await FindNamesAsync(found, members, cancellationToken);
        return Results.Ok(new ClaimQueueResponse([.. found.Select(file => ClaimCaseSummaryResponse.From(file, names))], hasMore));
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, IClaimDesk desk, ClaimCases cases, IMemberDirectory members,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out _))
            return Results.Forbid();

        Task<ClaimFile?> fileTask = desk.FindAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(fileTask, memberTask);

        if (await fileTask is not { } file)
            return Results.NotFound();
        if (await memberTask is { } member && file.Request.IsParty(member.Id))
            return Results.Forbid();

        Task<Dictionary<Guid, string>> namesTask = FindNamesAsync([file], members, cancellationToken);
        Task<List<ConversationAccess>> accessesTask = cases.FindAccessesAsync(id, file.Claim.ExchangeId, cancellationToken);
        await Task.WhenAll(namesTask, accessesTask);
        return Results.Ok(ClaimCaseResponse.From(file, await namesTask, await accessesTask));
    }

    private static Task<IResult> GetPhotoAsync(
        Guid id, Guid photoId, ClaimsPrincipal user, HttpContext context, IClaimDesk desk, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsModeratorAsync(
            id, user, desk, members,
            async (_, _) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return await desk.ReadPhotoAsync(id, photoId, cancellationToken) is { } photo
                    ? Results.Bytes(photo, "image/jpeg")
                    : Results.NotFound();
            },
            cancellationToken);

    /// <summary>Shows what the two members wrote to each other. Each call is recorded for good, before anything is read.</summary>
    private static Task<IResult> OpenConversationAsync(
        Guid id, ClaimsPrincipal user, IClaimDesk desk, ClaimCases cases, IMemberDirectory members,
        IConversationDirectory conversations, CancellationToken cancellationToken) =>
        AsModeratorAsync(
            id, user, desk, members,
            async (claim, accountId) =>
            {
                if (!claim.IsOpen)
                    return Results.Conflict();

                await cases.RecordAccessAsync(id, claim.ExchangeId, accountId, cancellationToken);
                Task<IReadOnlyList<ConversationMessage>> messagesTask = conversations.ReadAsync(claim.ExchangeId, cancellationToken);
                Task<Dictionary<Guid, string>> namesTask =
                    members.FindNamesAsync([claim.SharerId, claim.SeekerId], cancellationToken);
                await Task.WhenAll(messagesTask, namesTask);
                Dictionary<Guid, string> names = await namesTask;
                return Results.Ok((await messagesTask).Select(message => ReadMessageResponse.From(message, names)));
            },
            cancellationToken);

    /// <summary>Asks one of the two members something. They get 7 days to answer.</summary>
    private static Task<IResult> AskAsync(
        Guid id, Guid questionId, ClaimQuestionRequest form, ClaimsPrincipal user, IClaimDesk desk, IMemberDirectory members,
        TimeProvider clock, CancellationToken cancellationToken) =>
        AsModeratorAsync(
            id, user, desk, members,
            async (claim, accountId) =>
            {
                string text = form.Text?.Trim() ?? "";
                var errors = new Dictionary<string, string[]>();
                if (form.Of is not { } party || !Enum.IsDefined(party))
                    errors["of"] = ["Choose who should answer."];
                if (text.Length is 0 or > ClaimQuestion.TextMaxLength)
                    errors["text"] = [$"Write a question of up to {ClaimQuestion.TextMaxLength} characters."];
                if (errors.Count > 0)
                    return Results.ValidationProblem(errors);

                Guid memberId = form.Of == ClaimParty.Owner ? claim.SharerId : claim.SeekerId;
                // Nobody could answer it.
                if (await members.FindAsync(memberId, cancellationToken) is null)
                    return Results.Conflict();

                return ApiResults.NoContentOrConflict(await desk.AskAsync(
                    id,
                    new ClaimQuestion
                    {
                        Id = questionId,
                        ClaimId = id,
                        MemberId = memberId,
                        Text = text,
                        AskedBy = accountId,
                        AskedAtUtc = clock.GetUtcNow()
                    },
                    cancellationToken));
            },
            cancellationToken);

    private static Task<IResult> DecideAsync(
        Guid id, ClaimDecisionRequest form, ClaimsPrincipal user, IClaimDesk desk, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsModeratorAsync(
            id, user, desk, members,
            async (claim, accountId) =>
            {
                string reason = form.Reason?.Trim() ?? "";
                int? refund = null;
                var errors = new Dictionary<string, string[]>();
                if (form.Decision is not { } decision || !Enum.IsDefined(decision))
                    errors["decision"] = ["Choose what you decide."];
                if (reason.Length is 0 or > Claim.ReasonMaxLength)
                    errors["reason"] = [$"Give the reason, in up to {Claim.ReasonMaxLength} characters."];
                if (!string.IsNullOrWhiteSpace(form.Refund))
                {
                    refund = ConversationEndpoints.ParseAmount(form.Refund);
                    if (refund is null || refund > claim.RefundableCents)
                        errors["refund"] = ["Enter an amount such as 12.50, up to what can still be refunded, or leave it blank."];
                }
                return errors.Count > 0
                    ? Results.ValidationProblem(errors)
                    : ApiResults.NoContentOrConflict(await desk.DecideAsync(
                        id, form.Decision!.Value, reason, refund, form.Steps, accountId, cancellationToken));
            },
            cancellationToken);

    private static async Task<IResult> AsModeratorAsync(
        Guid id, ClaimsPrincipal user, IClaimDesk desk, IMemberDirectory members, Func<ClaimParties, string, Task<IResult>> action,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out string? accountId))
            return Results.Forbid();

        Task<ClaimParties?> claimTask = desk.FindPartiesAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(claimTask, memberTask);

        if (await claimTask is not { } claim)
            return Results.NotFound();
        if (await memberTask is { } member && claim.IsParty(member.Id))
            return Results.Forbid();

        return await action(claim, accountId);
    }

    private static Task<Dictionary<Guid, string>> FindNamesAsync(
        IEnumerable<ClaimFile> files, IMemberDirectory members, CancellationToken cancellationToken) =>
        members.FindNamesAsync(
            [.. files.SelectMany(file => new[] { file.Request.SharerId, file.Request.SeekerId }).Distinct()], cancellationToken);
}
