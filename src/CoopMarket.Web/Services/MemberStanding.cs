using System.Security.Claims;

namespace CoopMarket.Web.Services;

/// <summary>Whether the signed-in member may take part. Asks the API once for each page.</summary>
public sealed class MemberStanding(CoopMarketApiClient apiClient)
{
    /// <summary>Every page waits for the answer, so a slow API must not hold it up for long.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private Task<OwnSuspensionDto?>? _standing;

    /// <returns>
    ///     Why the member is suspended, or null when they aren't or nobody knows. The API refuses what they may not do, so
    ///     this only decides what a page offers.
    /// </returns>
    public async Task<SuspensionNoticeDto?> FindSuspensionAsync(HttpContext context) =>
        (await FindStandingAsync(context))?.Current;

    /// <returns>When a paused account will be deleted, or null when the account isn't paused or nobody knows.</returns>
    public async Task<PauseNoticeDto?> FindPauseAsync(HttpContext context) =>
        (await FindStandingAsync(context))?.Paused;

    private Task<OwnSuspensionDto?> FindStandingAsync(HttpContext context) => _standing ??= AskAsync(context);

    private async Task<OwnSuspensionDto?> AskAsync(HttpContext context)
    {
        // An account without a public name has no profile, so nobody can suspend or pause it.
        if (context.User.FindFirstValue("nickname") is not { Length: > 0 })
            return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(Patience);
        try
        {
            return (await apiClient.GetOwnSuspensionAsync(timeout.Token)).Value;
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            return null;
        }
    }
}
