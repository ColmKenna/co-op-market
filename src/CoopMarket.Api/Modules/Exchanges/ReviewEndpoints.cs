using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Pagination;

namespace CoopMarket.Api.Modules.Exchanges;

internal static class ReviewEndpoints
{
    public static void MapReviewEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPut("/api/v1/exchanges/{id:guid}/review", SaveAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);
        app.MapGet("/api/v1/members/{id:guid}/reviews", GetAboutAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);
    }

    /// <summary>Publishes or changes a member's review of the other, once their exchange has completed.</summary>
    private static Task<IResult> SaveAsync(
        Guid id, ReviewRequest form, ClaimsPrincipal user, Conversations conversations, Reviews reviews, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ConversationEndpoints.AsPartyAsync(
            id, user, conversations, members,
            async (exchange, member) =>
            {
                string comment = form.Comment?.Trim() ?? "";
                var errors = new Dictionary<string, string[]>();
                if (form.Rating is not (>= 1 and <= Review.BestRating))
                    errors["rating"] = [$"Choose a rating from 1 to {Review.BestRating}."];
                if (comment.Length is 0 or > Review.CommentMaxLength)
                    errors["comment"] = [$"Write a review of up to {Review.CommentMaxLength} characters."];
                if (errors.Count > 0)
                    return Results.ValidationProblem(errors);

                return ApiResults.NoContentOrConflict(
                    await reviews.SaveAsync(exchange, member.Id, form.Rating!.Value, comment, cancellationToken));
            },
            cancellationToken);

    private static async Task<IResult> GetAboutAsync(
        Guid id, int? page, ClaimsPrincipal user, Reviews reviews, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;

        Task<MemberSummary?> memberTask = members.FindVisibleAsync(id, user, cancellationToken);
        Task<(IReadOnlyList<MemberReviewEntry> Reviews, bool HasMore)> foundTask = reviews.FindAboutAsync(id, page ?? 1, cancellationToken);
        await Task.WhenAll(memberTask, foundTask);

        if (await memberTask is null)
            return Results.NotFound();

        (IReadOnlyList<MemberReviewEntry> found, bool hasMore) = await foundTask;
        Task<Dictionary<Guid, string>> namesTask = members.FindNamesAsync(
            [.. found.Select(review => review.AuthorId).Distinct()], cancellationToken);
        Task<Dictionary<Guid, ReviewSummary>> summaryTask = reviews.FindAsync([id], cancellationToken);
        await Task.WhenAll(namesTask, summaryTask);
        DisputeSummary? disputes = await reviews.FindDisputesAsync(id, cancellationToken);

        Dictionary<Guid, string> names = await namesTask;
        ReviewSummary? summary = (await summaryTask).GetValueOrDefault(id);
        return Results.Ok(new ReviewsResponse(
            summary,
            [.. found.Select(review => ReviewResponse.From(review, names.GetValueOrDefault(review.AuthorId)))],
            hasMore,
            disputes));
    }
}

/// <param name="Rating">From 1 to 5.</param>
/// <param name="Comment">What the member writes about the other.</param>
internal sealed record ReviewRequest(int? Rating, string? Comment);

/// <param name="Rating">From 1 to 5.</param>
/// <param name="Comment">What the member wrote.</param>
/// <param name="AuthorName">Who wrote it, or null when they left.</param>
/// <param name="CreatedAtUtc">When it was first published.</param>
/// <param name="EditedAtUtc">When it last changed, or null.</param>
internal sealed record ReviewResponse(
    int Rating, string Comment, string? AuthorName, DateTimeOffset CreatedAtUtc, DateTimeOffset? EditedAtUtc)
{
    public static ReviewResponse From(Review review, string? authorName) =>
        new(review.Rating, review.Comment, authorName, review.CreatedAtUtc, review.EditedAtUtc);

    public static ReviewResponse From(MemberReviewEntry review, string? authorName) =>
        new(review.Rating, review.Comment, authorName, review.CreatedAtUtc, review.EditedAtUtc);
}

/// <param name="Summary">Of every review, or null when there are none.</param>
/// <param name="Reviews">One page, newest first.</param>
/// <param name="HasMore">Whether another page follows.</param>
/// <param name="Disputes">The claims that moderators decided against the member in the last 2 years, or null.</param>
internal sealed record ReviewsResponse(
    ReviewSummary? Summary, IReadOnlyList<ReviewResponse> Reviews, bool HasMore, DisputeSummary? Disputes);

/// <param name="Count">How many claims.</param>
/// <param name="LatestAtUtc">When the last one was decided.</param>
internal sealed record DisputeSummary(int Count, DateTimeOffset LatestAtUtc);
