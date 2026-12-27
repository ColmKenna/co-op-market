using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Photos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Claim = CoopMarket.Api.Modules.Exchanges.Data.Claim;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Only the two members of a loan can see a claim about it. The owner raises it, and the borrower answers.</summary>
internal static class ClaimEndpoints
{
    private const long MaxRequestBytes = (ClaimStatement.MaxPhotos * (long)PhotoCleaner.MaxUploadBytes) + (1024 * 1024);

    public static void MapClaimEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder loan = app.MapGroup("/api/v1/exchanges/{id:guid}")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);
        loan.MapPut("/claims/{claimId:guid}", RaiseAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .DisableAntiforgery(); // callers send a token, not a cookie
        loan.MapPost("/giving-up", GiveUpAsync).AllowWhileSuspended();

        RouteGroupBuilder claims = app.MapGroup("/api/v1/claims/{id:guid}")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);
        claims.MapGet("/", GetAsync);
        claims.MapGet("/photos/{photoId:guid}", GetPhotoAsync);
        claims.MapPut("/wanted", AskAsync).AllowWhileSuspended();
        claims.MapPost("/acceptance", AcceptAsync).AllowWhileSuspended();
        claims.MapPut("/statements/{statementId:guid}", DisputeAsync).AllowWhileSuspended()
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .DisableAntiforgery();
        claims.MapPut("/answers/{questionId:guid}", AnswerAsync).AllowWhileSuspended();
        claims.MapPost("/withdrawal", WithdrawAsync).AllowWhileSuspended();
    }

    private static Task<IResult> RaiseAsync(
        Guid id, Guid claimId, [FromForm] string? kind, [FromForm] string? text, [FromForm] string? wanted,
        IFormFileCollection photos, ClaimsPrincipal user, Conversations conversations, Claims claims, IMemberDirectory members,
        PhotoCleaner cleaner, TimeProvider clock, CancellationToken cancellationToken) =>
        ConversationEndpoints.AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                if (member.Id != exchange.Request.SharerId)
                    return Results.Forbid();

                (string said, Dictionary<string, string[]> errors) = CheckStatement(text, photos);
                if (!Enum.TryParse(kind, ignoreCase: true, out ClaimKind parsed) || !Enum.IsDefined(parsed))
                    errors["kind"] = ["Choose what happened."];
                string asked = CheckWanted(wanted, errors);
                if (errors.Count > 0)
                    return Results.ValidationProblem(errors);
                if (await cleaner.CleanAsync(photos, cancellationToken) is not { } pictures)
                    return NotAPhoto();
                // Nobody could answer it.
                if (await members.FindAsync(exchange.Request.SeekerId, cancellationToken) is null)
                    return Results.Conflict();

                DateTimeOffset now = clock.GetUtcNow();
                return Answer(await claims.RaiseAsync(
                    new Claim
                    {
                        Id = claimId,
                        ExchangeId = id,
                        Kind = parsed,
                        RaisedAtUtc = now,
                        Wanted = asked,
                        WantedId = Guid.NewGuid()
                    },
                    new ClaimStatement { Id = Guid.NewGuid(), AuthorId = member.Id, Text = said, SentAtUtc = now },
                    pictures, cancellationToken));
            },
            cancellationToken);

    /// <summary>Closes a loan, because the item isn't coming back. Only its owner may, once a claim about it was dealt with.</summary>
    private static Task<IResult> GiveUpAsync(
        Guid id, ClaimsPrincipal user, Conversations conversations, Claims claims, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ConversationEndpoints.AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) => member.Id == exchange.Request.SharerId
                ? Answer(await claims.GiveUpAsync(id, cancellationToken))
                : Results.Forbid(),
            cancellationToken);

    private static Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Claims claims, IMemberDirectory members, IOptions<SuspensionOptions> options,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, claims, members, _ => null,
            async (claim, member) =>
            {
                ListingRequest request = claim.Exchange.Request;
                Task<MemberSummary?> otherMemberTask = members.FindAsync(request.OtherMember(member.Id), cancellationToken);
                Task<ILookup<Guid, Guid>> photosTask = claims.FindPhotoIdsAsync([claim], cancellationToken);
                await Task.WhenAll(otherMemberTask, photosTask);

                return Results.Ok(ClaimResponse.From(
                    claim, request, member.Id, (await otherMemberTask)?.DisplayName, await photosTask)
                    with { ContactEmail = claim.Status == ClaimStatus.Decided ? options.Value.ContactEmail : null });
            },
            cancellationToken);

    private static Task<IResult> GetPhotoAsync(
        Guid id, Guid photoId, ClaimsPrincipal user, HttpContext context, Claims claims, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, claims, members, _ => null,
            async (_, _) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return await claims.ReadPhotoAsync(id, photoId, cancellationToken) is { } photo
                    ? Results.Bytes(photo, "image/jpeg")
                    : Results.NotFound();
            },
            cancellationToken);

    /// <summary>Asks for something else. Only the owner may.</summary>
    private static Task<IResult> AskAsync(
        Guid id, WantedRequest form, ClaimsPrincipal user, Claims claims, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, claims, members, request => request.SharerId,
            async (_, _) =>
            {
                var errors = new Dictionary<string, string[]>();
                string wanted = CheckWanted(form.Wanted, errors);
                return errors.Count > 0
                    ? Results.ValidationProblem(errors)
                    : Answer(await claims.AskAsync(id, wanted, cancellationToken));
            },
            cancellationToken);

    /// <summary>Takes responsibility and accepts what the owner asks for. Only the borrower may.</summary>
    private static Task<IResult> AcceptAsync(
        Guid id, AcceptanceRequest form, ClaimsPrincipal user, Claims claims, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, claims, members, request => request.SeekerId,
            async (_, _) => Answer(await claims.AcceptAsync(id, form.WantedId, cancellationToken)), cancellationToken);

    /// <summary>Disagrees, and says why. Only the borrower may.</summary>
    private static Task<IResult> DisputeAsync(
        Guid id, Guid statementId, [FromForm] string? text, IFormFileCollection photos, ClaimsPrincipal user, Claims claims,
        IMemberDirectory members, PhotoCleaner cleaner, TimeProvider clock, CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, claims, members, request => request.SeekerId,
            async (_, member) =>
            {
                (string said, Dictionary<string, string[]> errors) = CheckStatement(text, photos);
                if (errors.Count > 0)
                    return Results.ValidationProblem(errors);
                if (await cleaner.CleanAsync(photos, cancellationToken) is not { } pictures)
                    return NotAPhoto();

                return Answer(await claims.DisputeAsync(
                    id,
                    new ClaimStatement
                    {
                        Id = statementId,
                        ClaimId = id,
                        AuthorId = member.Id,
                        Text = said,
                        SentAtUtc = clock.GetUtcNow()
                    },
                    pictures, cancellationToken));
            },
            cancellationToken);

    /// <summary>Answers a moderator's question. Only the member it was put to may.</summary>
    private static Task<IResult> AnswerAsync(
        Guid id, Guid questionId, AnswerToQuestionRequest form, ClaimsPrincipal user, Claims claims, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, claims, members, _ => null,
            async (claim, member) =>
            {
                if (claim.Questions.Find(asked => asked.Id == questionId) is not { } question)
                    return Results.NotFound();
                if (question.MemberId != member.Id)
                    return Results.Forbid();

                return form.Answer?.Trim() is { Length: > 0 and <= ClaimStatement.TextMaxLength } text
                    ? Answer(await claims.AnswerAsync(id, questionId, member.Id, text, cancellationToken))
                    : Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["answer"] = [$"Write an answer of up to {ClaimStatement.TextMaxLength} characters."]
                    });
            },
            cancellationToken);

    /// <summary>Takes a claim back. Only the owner may.</summary>
    private static Task<IResult> WithdrawAsync(
        Guid id, ClaimsPrincipal user, Claims claims, IMemberDirectory members, CancellationToken cancellationToken) =>
        AsPartyAsync(
            id, user, claims, members, request => request.SharerId,
            async (_, _) => Answer(await claims.WithdrawAsync(id, cancellationToken)), cancellationToken);

    /// <summary>Does something for one of the two members, and refuses anyone else.</summary>
    /// <param name="onlyFor">Which of the two may do it, or null for both.</param>
    private static async Task<IResult> AsPartyAsync(
        Guid id, ClaimsPrincipal user, Claims claims, IMemberDirectory members, Func<ListingRequest, Guid?> onlyFor,
        Func<Claim, MemberSummary, Task<IResult>> action, CancellationToken cancellationToken)
    {
        Task<Claim?> claimTask = claims.FindAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(claimTask, memberTask);

        if (await claimTask is not { } claim)
            return Results.NotFound();
        ListingRequest request = claim.Exchange.Request;
        if (await memberTask is not { } member || !request.IsParty(member.Id) ||
            (onlyFor(request) ?? member.Id) != member.Id)
            return Results.Forbid();

        return await action(claim, member);
    }

    private static (string Text, Dictionary<string, string[]> Errors) CheckStatement(string? text, IFormFileCollection photos)
    {
        string said = text?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (said.Length is 0 or > ClaimStatement.TextMaxLength)
            errors["text"] = [$"Say what happened, in up to {ClaimStatement.TextMaxLength} characters."];
        if (photos.Count > ClaimStatement.MaxPhotos)
            errors["photos"] = [$"Send up to {ClaimStatement.MaxPhotos} photos."];
        else if (photos.Any(photo => photo.Length > PhotoCleaner.MaxUploadBytes))
            errors["photos"] = [$"Each photo can be up to {PhotoCleaner.MaxUploadBytes / 1024 / 1024} MB."];
        return (said, errors);
    }

    private static string CheckWanted(string? wanted, Dictionary<string, string[]> errors)
    {
        string asked = wanted?.Trim() ?? "";
        if (asked.Length is 0 or > Claim.WantedMaxLength)
            errors["wanted"] = [$"Say what would put it right, in up to {Claim.WantedMaxLength} characters."];
        return asked;
    }

    private static IResult NotAPhoto() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["photos"] = [PhotoCleaner.NotAPhoto] });

    private static IResult Answer(bool isDone) => isDone ? Results.NoContent() : Results.Conflict();
}

/// <param name="Wanted">What would put it right.</param>
internal sealed record WantedRequest(string? Wanted);

/// <param name="Answer">What the member says.</param>
internal sealed record AnswerToQuestionRequest(string? Answer);

/// <param name="WantedId">What the borrower saw when they accepted.</param>
internal sealed record AcceptanceRequest(Guid WantedId);

/// <param name="IsYours">Whether whoever asks wrote it.</param>
/// <param name="IsDeleted">Whether its author left, so that what they said is gone.</param>
internal sealed record ClaimStatementResponse(
    bool IsYours, string Text, DateTimeOffset SentAtUtc, bool IsDeleted, IReadOnlyList<Guid> PhotoIds);

/// <param name="Id">To answer it by. The statement that answers it follows it.</param>
/// <param name="IsForYou">Whether whoever asks should answer it. Otherwise the other member should.</param>
/// <param name="Text">What the moderator wants to know.</param>
/// <param name="AskedAtUtc">When they asked.</param>
/// <param name="AnswerByUtc">Until when a moderator waits for the answer.</param>
/// <param name="Answer">The answer, or null.</param>
internal sealed record ClaimQuestionResponse(
    Guid Id, bool IsForYou, string Text, DateTimeOffset AskedAtUtc, DateTimeOffset AnswerByUtc, ClaimStatementResponse? Answer);

/// <param name="Id">The claim.</param>
/// <param name="ExchangeId">The loan that it is about.</param>
/// <param name="ListingTitle">What was lent.</param>
/// <param name="IsYours">Whether whoever asks raised it. Otherwise they borrowed the item.</param>
/// <param name="MemberName">The other member, or null when they left or it is known already.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Status">How it stands.</param>
/// <param name="RaisedAtUtc">When it was raised.</param>
/// <param name="AnswerByUtc">Until when the borrower can answer before moderators decide.</param>
/// <param name="Wanted">What would put it right. Empty when the owner left before it was settled.</param>
/// <param name="WantedId">To accept it by.</param>
/// <param name="ClosedAtUtc">Null while it is open.</param>
/// <param name="Statements">Oldest first, without the answers to questions.</param>
/// <param name="Questions">What moderators asked, oldest first.</param>
/// <param name="Decision">What a moderator decided, or null.</param>
/// <param name="Reason">Why.</param>
/// <param name="ContactEmail">Where either member can object to the decision, or null.</param>
internal sealed record ClaimResponse(
    Guid Id, Guid ExchangeId, string ListingTitle, bool IsYours, string? MemberName, ClaimKind Kind, ClaimStatus Status,
    DateTimeOffset RaisedAtUtc, DateTimeOffset AnswerByUtc, string Wanted, Guid WantedId, DateTimeOffset? ClosedAtUtc,
    IReadOnlyList<ClaimStatementResponse> Statements, IReadOnlyList<ClaimQuestionResponse> Questions, ClaimDecision? Decision,
    string? Reason, string? ContactEmail = null)
{
    /// <param name="claim">The claim with its statements.</param>
    /// <param name="request">The request that led to the loan.</param>
    /// <param name="viewerId">Which of the two members asks.</param>
    /// <param name="memberName">The other one's name, or null.</param>
    /// <param name="photos">The IDs of each statement's photos.</param>
    public static ClaimResponse From(
        Claim claim, ListingRequest request, Guid viewerId, string? memberName, ILookup<Guid, Guid> photos)
    {
        return new ClaimResponse(
            claim.Id, claim.ExchangeId, request.ListingTitle, request.SharerId == viewerId, memberName, claim.Kind, claim.Status,
            claim.RaisedAtUtc, claim.AnswerByUtc, claim.Wanted, claim.WantedId, claim.ClosedAtUtc,
            [.. claim.Statements.Where(statement => !claim.Questions.Exists(question => question.Id == statement.Id)).Select(Describe)],
            [
                .. claim.Questions.Select(question => new ClaimQuestionResponse(
                    question.Id, question.MemberId == viewerId, question.Text, question.AskedAtUtc, question.AnswerByUtc,
                    claim.Statements.Find(statement => statement.Id == question.Id) is { } answer ? Describe(answer) : null))
            ],
            claim.Decision, claim.Reason);

        ClaimStatementResponse Describe(ClaimStatement statement) => new(
            statement.AuthorId == viewerId, statement.Text, statement.SentAtUtc, statement.IsDeleted, [.. photos[statement.Id]]);
    }
}
