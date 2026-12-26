using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Pagination;

namespace CoopMarket.Api.Modules.Alerts;

internal static class AlertsEndpoints
{
    private const int MaxSeenAtOnce = 1000;
    private const int RecentAlertsCount = 5;

    public static void MapAlertsEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder alerts = app.MapGroup("/api/v1/alerts")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(AlertsModule.Name);

        alerts.MapGet("/", GetAsync);
        alerts.MapGet("/unseen", CountUnseenAsync);
        alerts.MapPost("/seen", MarkSeenAsync).AllowWhileSuspended();
    }

    private static async Task<IResult> GetAsync(
        int? page, ClaimsPrincipal user, AlertInbox inbox, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        List<Alert> urgent = await inbox.FindUrgentAsync(member.Id, cancellationToken);
        (IReadOnlyList<Alert> alerts, bool hasMore) = await inbox.FindAsync(member.Id, page ?? 1, cancellationToken);
        Dictionary<Guid, string> names = await members.FindNamesAsync(
            [.. urgent.Concat(alerts).Select(alert => alert.ActorId).OfType<Guid>().Distinct()], cancellationToken);
        return Results.Ok(new AlertsResponse([.. urgent.Select(Describe)], [.. alerts.Select(Describe)], hasMore));

        AlertResponse Describe(Alert alert) => new(
            alert.Id, alert.Kind, alert.SubjectId, alert.Title,
            alert.ActorId is { } actor ? names.GetValueOrDefault(actor) : null, alert.CreatedAtUtc, alert.IsSeen);
    }

    private static async Task<IResult> CountUnseenAsync(
        ClaimsPrincipal user, AlertInbox inbox, IMemberDirectory members, CancellationToken cancellationToken)
    {
        // Someone who has just joined may have no profile yet, and so no alerts.
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Ok(new UnseenResponse(0, []));

        int count = await inbox.CountUnseenAsync(member.Id, cancellationToken);
        List<Alert> recent = await inbox.FindRecentAsync(member.Id, RecentAlertsCount, cancellationToken);
        Dictionary<Guid, string> names = await members.FindNamesAsync(
            [.. recent.Select(alert => alert.ActorId).OfType<Guid>().Distinct()], cancellationToken);
        return Results.Ok(new UnseenResponse(
            count,
            [.. recent.Select(alert => new AlertResponse(
                alert.Id, alert.Kind, alert.SubjectId, alert.Title,
                alert.ActorId is { } actor ? names.GetValueOrDefault(actor) : null,
                alert.CreatedAtUtc, alert.IsSeen))]));
    }

    private static async Task<IResult> MarkSeenAsync(
        SeenRequest request, ClaimsPrincipal user, AlertInbox inbox, IMemberDirectory members,
        CancellationToken cancellationToken)
    {
        if (request.Ids is not { Length: <= MaxSeenAtOnce } ids)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["ids"] = [$"Send up to {MaxSeenAtOnce} IDs."]
            });
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        await inbox.MarkSeenAsync(member.Id, ids, cancellationToken);
        return Results.NoContent();
    }
}

internal sealed record SeenRequest(Guid[]? Ids);

internal sealed record UnseenResponse(int Count, IReadOnlyList<AlertResponse> Recent);

/// <param name="Id">The alert.</param>
/// <param name="Kind">What happened.</param>
/// <param name="SubjectId">The listing for <see cref="AlertKind.ListingChanged" />, and otherwise the request.</param>
/// <param name="Title">The listing's title.</param>
/// <param name="ActorName">Who did it, or null when nobody did or they left.</param>
/// <param name="CreatedAtUtc">When it happened.</param>
/// <param name="IsSeen">Whether the member has looked at it before.</param>
internal sealed record AlertResponse(
    Guid Id, AlertKind Kind, Guid SubjectId, string Title, string? ActorName, DateTimeOffset CreatedAtUtc, bool IsSeen);

/// <param name="Urgent">Every alert that still needs something done, whatever the page.</param>
/// <param name="Alerts">One page of the others.</param>
/// <param name="HasMore">Whether another page follows.</param>
internal sealed record AlertsResponse(
    IReadOnlyList<AlertResponse> Urgent, IReadOnlyList<AlertResponse> Alerts, bool HasMore);
