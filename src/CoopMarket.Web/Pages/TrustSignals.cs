using System.Globalization;
using CoopMarket.Web.Services;

namespace CoopMarket.Web.Pages;

/// <summary>What helps a member decide about someone, for <c>_TrustSignals.cshtml</c>.</summary>
/// <param name="DistanceKm">Roughly how far away they are, or null when that isn't known.</param>
/// <param name="AskForLocation">Whether to ask the viewer for their own location.</param>
/// <param name="Reviews">How they were reviewed, or null when nobody has.</param>
/// <param name="Verification">What was checked about them, or null when nothing was.</param>
/// <param name="IsVerificationPending">Whether evidence of theirs waits for a decision.</param>
/// <param name="Disputes">The claims that moderators decided against them lately, or null.</param>
/// <param name="VouchCount">How many members vouch for them.</param>
public sealed record TrustSignals(
    int? DistanceKm, bool AskForLocation, ReviewSummaryDto? Reviews, VerificationSummaryDto? Verification,
    bool IsVerificationPending = false, DisputeSummaryDto? Disputes = null, int VouchCount = 0)
{
    /// <summary>Such as "Rated 4.5 out of 5 in 2 reviews. 1 member vouches for them."</summary>
    public string ReviewsAndVouches => (Reviews, VouchCount) switch
    {
        (null, 0) => "No reviews or vouches yet.",
        ({ } reviews, 0) => $"{Describe(reviews)}. No vouches yet.",
        (null, var count) => $"No reviews yet. {DescribeVouches(count)}",
        ({ } reviews, var count) => $"{Describe(reviews)}. {DescribeVouches(count)}"
    };

    private static string DescribeVouches(int count) =>
        count == 1 ? "1 member vouches for them." : $"{count} members vouch for them.";

    /// <summary>Such as "Rated 4.5 out of 5 in 2 reviews".</summary>
    public static string Describe(ReviewSummaryDto reviews) =>
        string.Create(CultureInfo.InvariantCulture, $"Rated {reviews.Average:0.#} out of 5 in {reviews.Count} {(reviews.Count == 1 ? "review" : "reviews")}");

    /// <summary>Such as "1 dispute decided against this member, December 2026".</summary>
    public static string Describe(DisputeSummaryDto disputes) =>
        $"{(disputes.Count == 1 ? "1 dispute" : $"{disputes.Count} disputes")} decided against this member, {(disputes.Count == 1 ? "" : "the last in ")}{IrishTime.DescribeMonth(disputes.LatestAtUtc)}";

    /// <summary>Such as "Identity verified on 3 March 2027."</summary>
    public static string Describe(VerificationSummaryDto? verification)
    {
        if (verification is null)
            return "Not yet verified.";

        string identity = verification.IdentityAtUtc is { } identified ? $"Identity verified on {IrishTime.DescribeDay(identified)}." : "";
        string address = verification.AddressAtUtc is not { } checkedAt ? ""
            : verification.HasMoved ? $"Verified (previous address) on {IrishTime.DescribeDay(checkedAt)}."
            : $"Address verified on {IrishTime.DescribeDay(checkedAt)}.";
        return $"{identity} {address}".Trim();
    }

    /// <summary>The short form for a list, or null when nothing was checked.</summary>
    public static string? DescribeBriefly(VerificationSummaryDto? verification) => verification switch
    {
        null => null,
        { IdentityAtUtc: null, HasMoved: true } => "Verified (previous address)",
        _ => "Verified"
    };
}

internal static class TrustSignalsExtensions
{
    /// <summary>Whether to ask a member for their location because a distance is missing. The answer is yes only once.</summary>
    public static async Task<bool> ShouldAskForLocationAsync(
        this CoopMarketApiClient apiClient, int? distanceKm, CancellationToken cancellationToken) =>
        distanceKm is null && (await apiClient.TakeAreaPromptAsync(cancellationToken)).Value is { Show: true };
}
