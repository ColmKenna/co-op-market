using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.BuyingGroups;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Customer)]
public sealed class IndexModel(CoopMarketApiClient api) : PageModel
{
    public GroupPageDto? Groups { get; private set; }
    public bool Mine { get; private set; }
    public int Number { get; private set; }

    public async Task<IActionResult> OnGetAsync(bool mine, int? number, CancellationToken token)
    {
        Mine = mine;
        Number = PageNumberClamp.Clamp(number ?? 1);
        var result = await api.BuyingGroupsAsync(mine, Number, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Groups = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostDismissAsync(Guid id, string? returnUrl, CancellationToken token)
    {
        var result = await api.DismissGroupSuggestionAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["StatusMessage"] = "Suggestion dismissed.";
        return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToPage("Index");
    }
}
