using System.Globalization;
using System.Net;
using System.Security.Claims;
using CoopMarket.Web.Services;
using CoopMarket.Web.Sessions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

/// <summary>
///     Lets members delete their own account, a suspended one too. They sign in again first. The API checks everything
///     again, so this only decides what the page offers.
/// </summary>
[Authorize]
internal sealed class DeleteModel(CoopMarketApiClient apiClient, EndedSessions endedSessions, TimeProvider clock) : PageModel
{
    /// <summary>How long ago the member may have signed in. The API has the same limit.</summary>
    private static readonly TimeSpan FreshSignIn = TimeSpan.FromMinutes(5);

    public string DisplayName => User.FindFirstValue("nickname") ?? "";

    /// <summary>What they still have to finish with other members.</summary>
    public IReadOnlyList<RequestSummaryDto> Unfinished { get; private set; } = [];

    public bool IsStaff { get; private set; }
    public bool IsFresh { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>Whether only the deletion itself failed, so that the button is still offered.</summary>
    public bool CanRetry { get; private set; }

    /// <summary>Whether something was still unfinished when they confirmed.</summary>
    public bool WasTooLate { get; private set; }

    /// <summary>Whether they waited too long before they confirmed.</summary>
    public bool SignInExpired { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // An account without a public name has no profile.
        if (DisplayName.Length == 0)
            return RedirectToPage("/Index");

        RequestSummaryDto[]? requests = (await apiClient.GetRequestsAsync(listingId: null, cancellationToken)).Value;
        AccountDto? account = (await apiClient.GetAccountAsync(cancellationToken)).Value;
        Unfinished = [.. (requests ?? []).Where(request => request.Status == RequestStatus.Accepted)];
        IsStaff = account is { CanModerate: true };
        ApiFailed = requests is null || account is null;
        IsFresh = long.TryParse(User.FindFirstValue("auth_time"), CultureInfo.InvariantCulture, out long signedInAt) &&
                  clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(signedInAt) <= FreshSignIn;
        return Page();
    }

    /// <summary>Asks for the password again, and for the second factor if they use one.</summary>
    public IActionResult OnPostSignIn() =>
        Challenge(
            new OpenIdConnectChallengeProperties { RedirectUri = Url.Page("/Account/Delete"), Prompt = "login" },
            OpenIdConnectDefaults.AuthenticationScheme);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.DeleteAccountAsync(cancellationToken);
        if (result.Value is null)
        {
            IActionResult page = await OnGetAsync(cancellationToken);
            WasTooLate = result.Status == HttpStatusCode.Conflict;
            SignInExpired = result.Status == HttpStatusCode.Unauthorized;
            IsFresh &= !SignInExpired;
            CanRetry = !ApiFailed;
            ApiFailed |= result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
            return page;
        }

        // On every device. The sign-in server's clock set the sign-in time, and may be ahead of this one.
        await endedSessions.EndAllAsync(
            User.FindFirstValue("sub")!, clock.GetUtcNow() + TimeSpan.FromMinutes(1), cancellationToken);
        return SignOut(
            new AuthenticationProperties { RedirectUri = Url.Page("/Account/Deleted") },
            CookieAuthenticationDefaults.AuthenticationScheme,
            OpenIdConnectDefaults.AuthenticationScheme);
    }
}
