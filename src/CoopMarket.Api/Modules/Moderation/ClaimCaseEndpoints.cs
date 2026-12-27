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
        if (user.FindFirstValue("sub") is not { Length: > 0 })
            return Results.Forbid();
        if (await desk.FindAsync(id, cancellationToken) is not { } file)
            return Results.NotFound();
        if (await members.FindAsync(user, cancellationToken) is { } member && file.Request.IsParty(member.Id))
            return Results.Forbid();

        return Results.Ok(ClaimCaseResponse.From(
            file, await FindNamesAsync([file], members, cancellationToken),
            await cases.FindAccessesAsync(id, file.Claim.ExchangeId, cancellationToken)));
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
                IReadOnlyList<ConversationMessage> messages = await conversations.ReadAsync(claim.ExchangeId, cancellationToken);
                Dictionary<Guid, string> names = await members.FindNamesAsync([claim.SharerId, claim.SeekerId], cancellationToken);
                return Results.Ok(messages.Select(message => ReadMessageResponse.From(message, names)));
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

                return Answer(await desk.AskAsync(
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
            async (_, accountId) =>
            {
                string reason = form.Reason?.Trim() ?? "";
                var errors = new Dictionary<string, string[]>();
                if (form.Decision is not { } decision || !Enum.IsDefined(decision))
                    errors["decision"] = ["Choose what you decide."];
                if (reason.Length is 0 or > Claim.ReasonMaxLength)
                    errors["reason"] = [$"Give the reason, in up to {Claim.ReasonMaxLength} characters."];
                return errors.Count > 0
                    ? Results.ValidationProblem(errors)
                    : Answer(await desk.DecideAsync(id, form.Decision!.Value, reason, form.Steps, accountId, cancellationToken));
            },
            cancellationToken);

    private static async Task<IResult> AsModeratorAsync(
        Guid id, ClaimsPrincipal user, IClaimDesk desk, IMemberDirectory members, Func<ClaimParties, string, Task<IResult>> action,
        CancellationToken cancellationToken)
    {
        if (user.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return Results.Forbid();
        if (await desk.FindPartiesAsync(id, cancellationToken) is not { } claim)
            return Results.NotFound();
        if (await members.FindAsync(user, cancellationToken) is { } member && claim.IsParty(member.Id))
            return Results.Forbid();

        return await action(claim, accountId);
    }

    private static Task<Dictionary<Guid, string>> FindNamesAsync(
        IEnumerable<ClaimFile> files, IMemberDirectory members, CancellationToken cancellationToken) =>
        members.FindNamesAsync(
            [.. files.SelectMany(file => new[] { file.Request.SharerId, file.Request.SeekerId }).Distinct()], cancellationToken);

    private static IResult Answer(bool isDone) => isDone ? Results.NoContent() : Results.Conflict();
}
