using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Pagination;

namespace CoopMarket.Api.Modules.Ordering;

/// <param name="Stars">From 1 to 5.</param>
/// <param name="Text">What others should know, or null.</param>
/// <param name="Topics">What it is about, or null.</param>
internal sealed record RatingInput(int? Stars, string? Text, RatingTopic[]? Topics)
{
    public string? CleanText => string.IsNullOrWhiteSpace(Text) ? null : Text.Trim().ReplaceLineEndings("\n");
    public List<RatingTopic> CleanTopics => [.. (Topics ?? []).Distinct().Order()];

    public Dictionary<string, string[]> Validate()
    {
        Dictionary<string, string[]> errors = [];
        if (Stars is not (>= 1 and <= Rating.Best))
            errors["stars"] = [$"Choose from 1 to {Rating.Best} stars."];
        if (CleanText?.Length > Rating.TextLimit)
            errors["text"] = [$"Use at most {Rating.TextLimit} characters."];
        if (Topics?.All(Enum.IsDefined) == false)
            errors["topics"] = ["Choose from the list."];
        return errors;
    }
}

internal static class RatingEndpoints
{
    public static void MapRatingEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPut("/api/v1/orders/{id:guid}/ratings/{ratingId:guid}", SaveAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy).WithTags(OrderingModule.Name);
        app.MapGet("/api/v1/members/{id:guid}/buyer-ratings", FindAboutBuyerAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy).WithTags(OrderingModule.Name);
    }

    /// <summary>Publishes what the buyer or the seller of an order thinks of the other.</summary>
    private static async Task<IResult> SaveAsync(
        Guid id, Guid ratingId, RatingInput input, ClaimsPrincipal user, IMemberDirectory members, Ratings ratings,
        CancellationToken token)
    {
        if (input.Validate() is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        return await ratings.SaveAsync(id, ratingId, member.Id, input, token) switch
        {
            RatingResult.NotFound => Results.NotFound(),
            var result => ApiResults.NoContentOrConflict(result == RatingResult.Done)
        };
    }

    /// <summary>What sellers think of a member as a buyer. What buyers think of a seller is in the catalogue, under the business.</summary>
    private static async Task<IResult> FindAboutBuyerAsync(
        Guid id, int? page, ClaimsPrincipal user, IMemberDirectory members, Ratings ratings, CancellationToken token)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;
        return await members.FindVisibleAsync(id, user, token) is null
            ? Results.NotFound()
            : Results.Ok(await ratings.FindAboutBuyerAsync(id, page ?? 1, token));
    }
}
