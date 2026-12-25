using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Photos;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Api.Modules.Members;

/// <summary>For members who send evidence, and for administrators who check it. Nobody can check their own.</summary>
internal static class VerificationEndpoints
{
    private const int MaxPage = 1000;
    private const long MaxRequestBytes = (Verification.MaxPictures * (long)PhotoCleaner.MaxUploadBytes) + (1024 * 1024);

    public static void MapVerificationEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder own = app.MapGroup("/api/v1/members/me/verifications")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(MembersModule.Name);
        own.MapGet("/", GetOwnAsync);
        own.MapPut("/{id:guid}", SendAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .DisableAntiforgery(); // callers send a token, not a cookie
        own.MapDelete("/{id:guid}", WithdrawAsync).AllowWhileSuspended();

        RouteGroupBuilder all = app.MapGroup("/api/v1/verifications")
            .RequireAuthorization(CoopMarketAuthPolicies.AdminApiScopePolicy)
            .WithTags(MembersModule.Name);
        all.MapGet("/", GetQueueAsync);
        all.MapGet("/{id:guid}", GetAsync);
        all.MapGet("/{id:guid}/pictures/{pictureId:guid}", GetPictureAsync);
        all.MapPost("/{id:guid}/decision", DecideAsync);
    }

    private static async Task<IResult> GetOwnAsync(
        ClaimsPrincipal user, Verifications verifications, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        Verification? latest = await verifications.FindLatestAsync(member.Id, cancellationToken);
        return Results.Ok(new OwnVerificationResponse(
            (await verifications.FindAsync([member.Id], cancellationToken)).GetValueOrDefault(member.Id), member.Area?.Name,
            latest is null
                ? null
                : new OwnSubmissionResponse(latest.Id, latest.Kind, latest.Status, latest.SentAtUtc, latest.Reason, latest.HasMoved)));
    }

    private static async Task<IResult> SendAsync(
        Guid id, [FromForm] string? kind, [FromForm] string? fullName, IFormFileCollection photos, ClaimsPrincipal user,
        Verifications verifications, IMemberDirectory members, PhotoCleaner cleaner, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        Dictionary<string, string[]> errors = ValidateSubmission(kind, fullName, photos, member, out VerificationKind parsed, out string name);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (await cleaner.CleanAsync(photos, cancellationToken) is not { } pictures)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["photos"] = [PhotoCleaner.NotAPhoto] });

        return await verifications.SendAsync(id, member, parsed, name, pictures, cancellationToken)
            ? Results.NoContent()
            : Results.Conflict();
    }

    private static async Task<IResult> WithdrawAsync(
        Guid id, ClaimsPrincipal user, Verifications verifications, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await verifications.FindAsync(id, cancellationToken) is not { } verification)
            return Results.NotFound();
        if ((await members.FindAsync(user, cancellationToken))?.Id != verification.MemberId)
            return Results.Forbid();

        return await verifications.WithdrawAsync(id, cancellationToken) || verification.Status == VerificationStatus.Withdrawn
            ? Results.NoContent()
            : Results.Conflict();
    }

    private static async Task<IResult> GetQueueAsync(
        int? page, ClaimsPrincipal user, Verifications verifications, IMemberDirectory members, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (page is < 1 or > MaxPage)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["page"] = [$"Choose a page from 1 to {MaxPage}."]
            });

        (IReadOnlyList<WaitingVerification> waiting, bool hasMore) = await verifications.FindWaitingAsync(
            (await members.FindAsync(user, cancellationToken))?.Id, page ?? 1, cancellationToken);
        DateTimeOffset late = clock.GetUtcNow() - Verifications.LateAfter;
        return Results.Ok(new VerificationQueueResponse(
            [
                .. waiting.Select(verification => new WaitingVerificationResponse(
                    verification.Id, verification.MemberName, verification.Kind, verification.Place, verification.IsNewAddress,
                    verification.SentAtUtc, verification.SentAtUtc < late))
            ],
            hasMore));
    }

    private static Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, HttpContext context, Verifications verifications, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsAdministratorAsync(
            id, user, verifications, members,
            async (verification, _) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Results.Ok(new VerificationResponse(
                    verification.Id, verification.MemberId,
                    (await members.FindAsync(verification.MemberId, cancellationToken))?.DisplayName,
                    verifications.ReadFullName(verification), verification.Kind, verification.Place, verification.HasMoved,
                    verification.Kind == VerificationKind.Address &&
                    await verifications.HasApprovedAddressAsync(verification.MemberId, cancellationToken),
                    verification.SentAtUtc, verification.Status, verification.DecidedAtUtc, verification.Reason,
                    await verifications.FindPictureIdsAsync(id, cancellationToken)));
            },
            cancellationToken);

    /// <summary>Shows a picture. Each view is recorded for good, before the picture is read.</summary>
    private static Task<IResult> GetPictureAsync(
        Guid id, Guid pictureId, ClaimsPrincipal user, HttpContext context, Verifications verifications, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsAdministratorAsync(
            id, user, verifications, members,
            async (_, accountId) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return await verifications.ViewPictureAsync(id, pictureId, accountId, cancellationToken) is { } picture
                    ? Results.Bytes(picture, "image/jpeg")
                    : Results.NotFound();
            },
            cancellationToken);

    private static Task<IResult> DecideAsync(
        Guid id, DecisionRequest form, ClaimsPrincipal user, Verifications verifications, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        AsAdministratorAsync(
            id, user, verifications, members,
            async (_, accountId) =>
            {
                string reason = form.Reason?.Trim() ?? "";
                var errors = new Dictionary<string, string[]>();
                if (form.IsApproved is null)
                    errors["isApproved"] = ["Choose whether to approve it."];
                else if (form.IsApproved == false && reason.Length is 0 or > Verification.ReasonMaxLength)
                    errors["reason"] = [$"Give the reason, in up to {Verification.ReasonMaxLength} characters."];
                if (errors.Count > 0)
                    return Results.ValidationProblem(errors);

                return await verifications.DecideAsync(id, form.IsApproved!.Value ? null : reason, accountId, cancellationToken)
                    ? Results.NoContent()
                    : Results.Conflict();
            },
            cancellationToken);

    private static async Task<IResult> AsAdministratorAsync(
        Guid id, ClaimsPrincipal user, Verifications verifications, IMemberDirectory members,
        Func<Verification, string, Task<IResult>> action, CancellationToken cancellationToken)
    {
        if (user.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return Results.Forbid();
        if (await verifications.FindAsync(id, cancellationToken) is not { } verification)
            return Results.NotFound();
        if ((await members.FindAsync(user, cancellationToken))?.Id == verification.MemberId)
            return Results.Forbid();

        return await action(verification, accountId);
    }

    private static Dictionary<string, string[]> ValidateSubmission(
        string? kind, string? fullName, IFormFileCollection photos, MemberSummary member,
        out VerificationKind parsed, out string name)
    {
        name = fullName?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        ValidateKind(kind, member, errors, out parsed);
        if (name.Length is 0 or > Verification.FullNameMaxLength)
            errors["fullName"] = [$"Your account needs a full name of up to {Verification.FullNameMaxLength} characters."];
        if (photos.Count is 0 or > Verification.MaxPictures)
            errors["photos"] = [$"Send 1 to {Verification.MaxPictures} photos."];
        else if (photos.Any(photo => photo.Length > PhotoCleaner.MaxUploadBytes))
            errors["photos"] = [$"Each photo can be up to {PhotoCleaner.MaxUploadBytes / 1024 / 1024} MB."];
        return errors;
    }

    private static void ValidateKind(
        string? kind, MemberSummary member, Dictionary<string, string[]> errors, out VerificationKind parsed)
    {
        if (!Enum.TryParse(kind, ignoreCase: true, out parsed) || !Enum.IsDefined(parsed))
            errors["kind"] = ["Choose what to verify."];
        else if (parsed == VerificationKind.Address && member.Area is null)
            errors["kind"] = ["Set your location before you verify your address."];
    }
}

/// <param name="IsApproved">Whether the evidence shows what it should.</param>
/// <param name="Reason">Why it is rejected. The member reads it.</param>
internal sealed record DecisionRequest(bool? IsApproved, string? Reason);

/// <param name="Reason">Why it was rejected, or null.</param>
/// <param name="HasMoved">Whether the member chose another town since, for an address.</param>
internal sealed record OwnSubmissionResponse(
    Guid Id, VerificationKind Kind, VerificationStatus Status, DateTimeOffset SentAtUtc, string? Reason, bool HasMoved);

/// <param name="Summary">What other members see, or null when nothing was checked.</param>
/// <param name="Area">The member's town, or null. They need one to verify an address.</param>
/// <param name="Latest">What they sent last, unless they took it back, or null.</param>
internal sealed record OwnVerificationResponse(VerificationSummary? Summary, string? Area, OwnSubmissionResponse? Latest);

/// <param name="IsNewAddress">Whether an address of theirs was approved before.</param>
/// <param name="IsLate">Whether it has waited too long.</param>
internal sealed record WaitingVerificationResponse(
    Guid Id, string MemberName, VerificationKind Kind, string? Place, bool IsNewAddress, DateTimeOffset SentAtUtc, bool IsLate);

internal sealed record VerificationQueueResponse(IReadOnlyList<WaitingVerificationResponse> Waiting, bool HasMore);

/// <param name="MemberName">The name other members see, or null when they left.</param>
/// <param name="FullName">The name on their account, or null once it is decided.</param>
/// <param name="Place">The town they had chosen when they sent it, or null.</param>
/// <param name="HasMoved">Whether they chose another town since.</param>
/// <param name="IsNewAddress">Whether an address of theirs was approved before.</param>
/// <param name="DecidedAtUtc">Null while it waits.</param>
/// <param name="Reason">Why it was rejected, or null.</param>
/// <param name="PictureIds">None once it is decided.</param>
internal sealed record VerificationResponse(
    Guid Id, Guid MemberId, string? MemberName, string? FullName, VerificationKind Kind, string? Place, bool HasMoved,
    bool IsNewAddress, DateTimeOffset SentAtUtc, VerificationStatus Status, DateTimeOffset? DecidedAtUtc, string? Reason,
    IReadOnlyList<Guid> PictureIds);
