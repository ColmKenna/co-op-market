using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

/// <summary>Everything the member has on loan, soonest due first.</summary>
[Authorize]
public sealed class BorrowedModel(CoopMarketApiClient apiClient) : PageModel
{
    public IReadOnlyList<LoanDto>? Loans { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // An account without a public name has no profile to borrow with.
        if (User.FindFirstValue("nickname") is not { Length: > 0 })
            return RedirectToPage("/Index");

        Loans = (await apiClient.GetLoansAsync(cancellationToken)).Value;
        ApiFailed = Loans is null;
        return Page();
    }
}
