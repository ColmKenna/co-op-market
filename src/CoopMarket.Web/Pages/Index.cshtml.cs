using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

[AllowAnonymous]
public sealed class IndexModel(CoopMarketApiClient apiClient) : PageModel
{
    public CurrentUserDto? CurrentUser { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        if (User.Identity?.IsAuthenticated == true)
            CurrentUser = await apiClient.GetCurrentUserAsync(cancellationToken);
    }
}
