using System.Globalization;
using CoopMarket.Web.Services;

namespace CoopMarket.Web.Pages;

/// <summary>What helps a member decide about someone, for <c>_TrustSignals.cshtml</c>.</summary>
/// <param name="DistanceKm">Roughly how far away they are, or null when that isn't known.</param>
/// <param name="AskForLocation">Whether to ask the viewer for their own location.</param>
/// <param name="Reviews">How they were reviewed, or null when nobody has.</param>
public sealed record TrustSignals(int? DistanceKm, bool AskForLocation, ReviewSummaryDto? Reviews)
{
    /// <summary>Such as "Rated 4.5 out of 5 in 2 reviews".</summary>
    public static string Describe(ReviewSummaryDto reviews) =>
        string.Create(CultureInfo.InvariantCulture, $"Rated {reviews.Average:0.#} out of 5 in {reviews.Count} {(reviews.Count == 1 ? "review" : "reviews")}");
}

internal static class TrustSignalsExtensions
{
    /// <summary>Whether to ask a member for their location because a distance is missing. The answer is yes only once.</summary>
    public static async Task<bool> ShouldAskForLocationAsync(
        this CoopMarketApiClient apiClient, int? distanceKm, CancellationToken cancellationToken) =>
        distanceKm is null && (await apiClient.TakeAreaPromptAsync(cancellationToken)).Value is { Show: true };
}
