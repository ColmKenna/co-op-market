using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Pagination;

namespace CoopMarket.Api.Modules.Moderation;

/// <param name="Id">To act on it by.</param>
/// <param name="ExchangeId">What the payment is called at Stripe.</param>
/// <param name="OwnerName">Who was paid, or null when they left.</param>
/// <param name="PayerName">Who should get the money back, or null when they left.</param>
/// <param name="IsShareGone">Whether Stripe couldn't take the money back from the owner. Otherwise it couldn't refund the payer.</param>
internal sealed record FailedRefundResponse(
    Guid Id, Guid ExchangeId, string ListingTitle, string? OwnerName, string? PayerName, int Cents, bool IsShareGone,
    DateTimeOffset FailedAtUtc)
{
    public static FailedRefundResponse From(SharingRefund refund, Dictionary<Guid, string> names)
    {
        ListingRequest request = refund.Exchange.Request;
        return new FailedRefundResponse(
            refund.Id, refund.ExchangeId, request.ListingTitle, names.GetValueOrDefault(request.SharerId),
            names.GetValueOrDefault(request.SeekerId), refund.Cents, refund.IsShareGone, refund.FailedAtUtc!.Value);
    }
}

internal sealed record FailedRefundsResponse(IReadOnlyList<FailedRefundResponse> Refunds, bool HasMore);

/// <summary>Refunds that failed, for moderators. Nobody can handle a refund that they are part of.</summary>
internal static class RefundEndpoints
{
    public static void MapRefundEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder refunds = app.MapGroup("/api/v1/moderation/refunds")
            .RequireAuthorization(CoopMarketAuthPolicies.ModeratorPolicy)
            .WithTags(ModerationModule.Name);
        refunds.MapGet("/", GetQueueAsync);
        refunds.MapPost("/{id:guid}/retry", RetryAsync);
        refunds.MapPost("/{id:guid}/settlement", SettleAsync);
    }

    private static async Task<IResult> GetQueueAsync(
        int? page, ClaimsPrincipal user, IRefundDesk desk, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;

        (IReadOnlyList<SharingRefund> found, bool hasMore) = await desk.FindFailedAsync(
            (await members.FindAsync(user, cancellationToken))?.Id, page ?? 1, cancellationToken);
        Dictionary<Guid, string> names = await members.FindNamesAsync(
            [.. found.SelectMany(refund => new[] { refund.Exchange.Request.SharerId, refund.Exchange.Request.SeekerId }).Distinct()],
            cancellationToken);
        return Results.Ok(new FailedRefundsResponse([.. found.Select(refund => FailedRefundResponse.From(refund, names))], hasMore));
    }

    private static Task<IResult> RetryAsync(
        Guid id, ClaimsPrincipal user, IRefundDesk desk, IMemberDirectory members, CancellationToken cancellationToken) =>
        AsModeratorAsync(id, user, desk, members, _ => desk.RetryAsync(id, cancellationToken), cancellationToken);

    private static Task<IResult> SettleAsync(
        Guid id, ClaimsPrincipal user, IRefundDesk desk, IMemberDirectory members, CancellationToken cancellationToken) =>
        AsModeratorAsync(id, user, desk, members, accountId => desk.SettleAsync(id, accountId, cancellationToken), cancellationToken);

    private static async Task<IResult> AsModeratorAsync(
        Guid id, ClaimsPrincipal user, IRefundDesk desk, IMemberDirectory members, Func<string, Task<bool>> action,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out string? accountId))
            return Results.Forbid();
        if (await desk.FindRequestAsync(id, cancellationToken) is not { } request)
            return Results.NotFound();
        if (await members.FindAsync(user, cancellationToken) is { } member && request.IsParty(member.Id))
            return Results.Forbid();

        return ApiResults.NoContentOrConflict(await action(accountId));
    }
}
