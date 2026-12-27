using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Moderation;
using CoopMarket.Api.Pagination;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Members;

/// <summary>For administrators, and for the member they suspended.</summary>
internal static class SuspensionEndpoints
{
    public static void MapSuspensionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/members/me/suspension", GetOwnAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(MembersModule.Name);

        RouteGroupBuilder all = app.MapGroup("/api/v1")
            .RequireAuthorization(CoopMarketAuthPolicies.AdminApiScopePolicy)
            .WithTags(MembersModule.Name);
        all.MapGet("/suspensions", GetRunningAsync);
        all.MapGet("/members/{memberId:guid}/suspensions", GetHistoryAsync);
        all.MapPut("/suspensions/{id:guid}", StartAsync);
        all.MapPost("/suspensions/{id:guid}/ending", EndAsync);
    }

    private static async Task<IResult> GetOwnAsync(
        ClaimsPrincipal user, MembersDbContext db, IOptions<SuspensionOptions> options, CancellationToken cancellationToken)
    {
        if (user.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return Results.Ok(new OwnSuspensionResponse(null, null));

        var standing = await db.Members.AsNoTracking()
            .Where(member => member.AccountId == accountId)
            .Select(member => new
            {
                Suspension = db.Suspensions
                    .Where(suspension => suspension.MemberId == member.Id
                                         && suspension.EndedAtUtc == null
                                         && !db.Departures.Any(departure =>
                                             departure.MemberId == member.Id && departure.ConfirmedAtUtc != null))
                    .Select(suspension => new { suspension.Reason, suspension.StartedAtUtc })
                    .FirstOrDefault(),
                Pause = db.Departures
                    .Where(departure => departure.AccountId == member.AccountId
                                        && departure.ConfirmedAtUtc != null
                                        && departure.FinishedAtUtc == null
                                        && departure.DeleteAtUtc != null)
                    .Select(departure => new { departure.StartedAtUtc, departure.DeleteAtUtc })
                    .FirstOrDefault()
            })
            .SingleOrDefaultAsync(cancellationToken);

        SuspensionNotice? current = standing?.Suspension is { } running
            ? new SuspensionNotice(running.Reason, running.StartedAtUtc, options.Value.ContactEmail)
            : null;
        PauseNotice? paused = standing?.Pause is { DeleteAtUtc: { } deleteAtUtc } pause
            ? new PauseNotice(pause.StartedAtUtc, deleteAtUtc)
            : null;
        return Results.Ok(new OwnSuspensionResponse(current, paused));
    }

    private static async Task<IResult> GetRunningAsync(int? page, Suspensions suspensions, CancellationToken cancellationToken)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;

        (IReadOnlyList<RunningSuspension> running, bool hasMore) = await suspensions.FindRunningAsync(page ?? 1, cancellationToken);
        return Results.Ok(new RunningSuspensionsResponse(running, hasMore));
    }

    private static async Task<IResult> GetHistoryAsync(
        Guid memberId, ClaimsPrincipal user, IMemberDirectory members, Suspensions suspensions, CancellationToken cancellationToken)
    {
        MemberSummary? member = await members.FindAsync(memberId, cancellationToken);
        List<Suspension> history = await suspensions.FindHistoryAsync(memberId, cancellationToken);
        // The record of a member who left stays.
        if (member is null && history.Count == 0)
            return Results.NotFound();

        return Results.Ok(new SuspensionHistoryResponse(
            member?.DisplayName, member is not null && (await members.FindAsync(user, cancellationToken))?.Id == memberId,
            [
                .. history.Select(suspension => new SuspensionResponse(
                    suspension.Id, suspension.Reason, suspension.PrivateNote, suspension.CaseId, suspension.StartedBy,
                    suspension.StartedAtUtc, suspension.EndedBy, suspension.EndedAtUtc))
            ]));
    }

    private static async Task<IResult> StartAsync(
        Guid id, SuspendRequest form, ClaimsPrincipal user, IMemberDirectory members, Suspensions suspensions,
        IEscalations escalations, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (user.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return Results.Forbid();

        Dictionary<string, string[]> errors = ValidateSuspension(form, out string reason, out string? note);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (await members.FindAsync(form.MemberId, cancellationToken) is not { } member)
            return Results.NotFound();
        MemberSummary? administrator = await members.FindAsync(user, cancellationToken);
        if (administrator?.Id == member.Id)
            return Results.Forbid();
        if (!await IsAllowedForCaseAsync(form.CaseId, member, administrator?.Id, escalations, cancellationToken))
            return Results.Conflict();

        return await suspensions.StartAsync(
            new Suspension
            {
                Id = id,
                MemberId = member.Id,
                Reason = reason,
                PrivateNote = note,
                CaseId = form.CaseId,
                StartedBy = accountId,
                StartedAtUtc = clock.GetUtcNow()
            },
            cancellationToken)
            ? Results.NoContent()
            : Results.Conflict();
    }

    private static async Task<IResult> EndAsync(
        Guid id, ClaimsPrincipal user, Suspensions suspensions, CancellationToken cancellationToken)
    {
        if (user.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return Results.Forbid();

        return await suspensions.EndAsync(id, accountId, cancellationToken) ? Results.NoContent() : Results.Conflict();
    }

    private static Dictionary<string, string[]> ValidateSuspension(SuspendRequest form, out string reason, out string? note)
    {
        reason = form.Reason?.Trim() ?? "";
        note = string.IsNullOrWhiteSpace(form.PrivateNote) ? null : form.PrivateNote.Trim();
        var errors = new Dictionary<string, string[]>();
        if (reason.Length is 0 or > Suspension.TextMaxLength)
            errors["reason"] = [$"Give the reason, in up to {Suspension.TextMaxLength} characters."];
        if (note?.Length > Suspension.TextMaxLength)
            errors["privateNote"] = [$"Write up to {Suspension.TextMaxLength} characters."];
        return errors;
    }

    private static async Task<bool> IsAllowedForCaseAsync(
        Guid? caseId, MemberSummary member, Guid? administratorId, IEscalations escalations,
        CancellationToken cancellationToken) =>
        // A repeat of a suspension that is already on record still succeeds.
        caseId is not { } id || member.IsSuspended ||
        await escalations.IsWaitingAsync(id, member.Id, administratorId, cancellationToken);
}

/// <param name="MemberId">Whom to suspend.</param>
/// <param name="Reason">Why. The member reads it.</param>
/// <param name="PrivateNote">What only administrators read, or null.</param>
/// <param name="CaseId">The escalated case that led to it, or null.</param>
internal sealed record SuspendRequest(Guid MemberId, string? Reason, string? PrivateNote, Guid? CaseId);

/// <param name="Reason">Why, in the administrator's words.</param>
/// <param name="StartedAtUtc">Since when.</param>
/// <param name="ContactEmail">Where the member can object.</param>
internal sealed record SuspensionNotice(string Reason, DateTimeOffset StartedAtUtc, string ContactEmail);

/// <param name="Current">Null when whoever asks isn't suspended.</param>
/// <param name="Paused">Non-null when the account is paused for 90 days.</param>
internal sealed record OwnSuspensionResponse(SuspensionNotice? Current, PauseNotice? Paused = null);

internal sealed record RunningSuspensionsResponse(IReadOnlyList<RunningSuspension> Running, bool HasMore);

/// <param name="Id">The suspension.</param>
/// <param name="Reason">What the member reads.</param>
/// <param name="PrivateNote">What only administrators read, or null.</param>
/// <param name="CaseId">The escalated case that led to it, or null.</param>
/// <param name="StartedBy">The administrator's account.</param>
/// <param name="StartedAtUtc">When it began.</param>
/// <param name="EndedBy">The account of whoever reinstated the member. Null while it runs, or when the member left.</param>
/// <param name="EndedAtUtc">Null while it runs.</param>
internal sealed record SuspensionResponse(
    Guid Id, string Reason, string? PrivateNote, Guid? CaseId, string StartedBy, DateTimeOffset StartedAtUtc,
    string? EndedBy, DateTimeOffset? EndedAtUtc);

/// <param name="MemberName">Whose record it is, or null when they left.</param>
/// <param name="IsYou">Whether it is the administrator's own. They can't change it.</param>
/// <param name="Suspensions">Latest first.</param>
internal sealed record SuspensionHistoryResponse(
    string? MemberName, bool IsYou, IReadOnlyList<SuspensionResponse> Suspensions);
