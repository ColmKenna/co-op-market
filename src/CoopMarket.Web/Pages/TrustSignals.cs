using CoopMarket.Web.Services;

namespace CoopMarket.Web.Pages;

/// <summary>What helps a member decide about someone, for <c>_TrustSignals.cshtml</c>.</summary>
/// <param name="DistanceKm">Roughly how far away they are, or null when that isn't known.</param>
/// <param name="AskForLocation">Whether to ask the viewer for their own location.</param>
public sealed record TrustSignals(int? DistanceKm, bool AskForLocation);

internal static class TrustSignalsExtensions
{
    /// <summary>Whether to ask a member for their location because a distance is missing. The answer is yes only once.</summary>
    public static async Task<bool> ShouldAskForLocationAsync(
        this CoopMarketApiClient apiClient, int? distanceKm, CancellationToken cancellationToken) =>
        distanceKm is null && (await apiClient.TakeAreaPromptAsync(cancellationToken)).Value is { Show: true };
}
