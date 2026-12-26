using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

[Authorize]
public sealed class NotificationsModel(CoopMarketApiClient apiClient) : PageModel
{
    [BindProperty] public bool RequestsAndMessages { get; set; } = true;
    [BindProperty] public bool LoansAndReturns { get; set; } = true;
    [BindProperty] public bool ReviewsAndVouches { get; set; } = true;
    [BindProperty] public bool ReportsAndClaims { get; set; } = true;
    [BindProperty] public bool Business { get; set; } = true;

    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (User.FindFirstValue("nickname") is not { Length: > 0 } displayName)
            return RedirectToPage("/Index");

        ApiResult<MemberDto> profile = await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        if (profile.Value is null)
        {
            ApiFailed = true;
            return Page();
        }

        ApiResult<EmailPreferencesDto> result = await apiClient.GetEmailPreferencesAsync(cancellationToken);
        if (result.Value is not { } preferences)
        {
            ApiFailed = true;
            return Page();
        }

        RequestsAndMessages = preferences.RequestsAndMessages;
        LoansAndReturns = preferences.LoansAndReturns;
        ReviewsAndVouches = preferences.ReviewsAndVouches;
        ReportsAndClaims = preferences.ReportsAndClaims;
        Business = preferences.Business;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var input = new EmailPreferencesDto(
            RequestsAndMessages,
            LoansAndReturns,
            ReviewsAndVouches,
            ReportsAndClaims,
            Business);
        ApiResult<EmailPreferencesDto> result = await apiClient.SaveEmailPreferencesAsync(input, cancellationToken);
        if (result.Value is null)
        {
            ApiFailed = true;
            return Page();
        }

        TempData["StatusMessage"] = "Your email notification preferences are saved.";
        return RedirectToPage();
    }
}
