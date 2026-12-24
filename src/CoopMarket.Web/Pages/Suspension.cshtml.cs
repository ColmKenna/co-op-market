using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

/// <summary>Tells a member why they are suspended, and how to object.</summary>
[Authorize]
public sealed class SuspensionModel(CoopMarketApiClient apiClient) : PageModel
{
    public SuspensionNoticeDto? Notice { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        OwnSuspensionDto? own = (await apiClient.GetOwnSuspensionAsync(cancellationToken)).Value;
        Notice = own?.Current;
        ApiFailed = own is null;
    }
}
