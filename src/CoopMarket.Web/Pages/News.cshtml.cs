using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Customer)]
public sealed class NewsModel(CoopMarketApiClient api) : PageModel
{
    public CustomerNewsPageDto? Feed { get; private set; }
    public int Number { get; private set; }

    public async Task<IActionResult> OnGetAsync(int? number, CancellationToken token)
    {
        Number = PageNumberClamp.Clamp(number ?? 1);
        var response = await api.GetCustomerNewsAsync(Number, token);
        if (response.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Feed = response.Value;
        return Page();
    }
}
