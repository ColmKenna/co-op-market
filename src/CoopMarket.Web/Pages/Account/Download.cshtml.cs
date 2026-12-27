using System.Net;
using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

/// <summary>
///     Lets members download a copy of their own data, a suspended one too. They sign in again first. The API checks that
///     again, so this only decides what the page offers.
/// </summary>
[Authorize]
internal sealed class DownloadModel(CoopMarketApiClient apiClient, TimeProvider clock) : PageModel
{
    public string DisplayName => User.FindFirstValue("nickname") ?? "";
    public bool IsFresh { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>Whether they waited too long before they clicked.</summary>
    public bool SignInExpired { get; private set; }

    /// <summary>Whether another download was still running.</summary>
    public bool IsRunning { get; private set; }

    public IActionResult OnGet()
    {
        // An account without a public name has no profile.
        if (DisplayName.Length == 0)
            return RedirectToPage("/Index");

        IsFresh = FreshSignIn.IsFresh(User, clock);
        return Page();
    }

    public IActionResult OnPostSignIn() => FreshSignIn.AskFor(Url.Page("/Account/Download"));

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (DisplayName.Length == 0)
            return RedirectToPage("/Index");

        StreamedResponse copy = await apiClient.ExportDataAsync(cancellationToken);
        if (copy.Status == HttpStatusCode.NotFound)
        {
            copy.Dispose();
            // Someone may arrive here straight after joining, before they have a profile.
            await apiClient.EnsureOwnProfileAsync(DisplayName, cancellationToken);
            copy = await apiClient.ExportDataAsync(cancellationToken);
        }

        Response.RegisterForDispose(copy);
        if (copy is { Status: HttpStatusCode.OK, Content: { } content })
        {
            Response.Headers.CacheControl = "no-store";
            return File(content, "application/zip", copy.FileName ?? "coop-market-data.zip");
        }

        // The API has recorded the refusal. They are deleting their account.
        if (copy.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        SignInExpired = copy.Status == HttpStatusCode.Unauthorized;
        IsRunning = copy.Status == HttpStatusCode.Conflict;
        ApiFailed = !SignInExpired && !IsRunning;
        IsFresh = !SignInExpired && FreshSignIn.IsFresh(User, clock);
        return Page();
    }
}
