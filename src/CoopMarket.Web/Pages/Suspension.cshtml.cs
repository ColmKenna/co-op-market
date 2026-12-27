using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

/// <summary>Tells a member why they are suspended, and how to object.</summary>
[Authorize]
public sealed class SuspensionModel(MemberStanding standing) : PageModel
{
    public SuspensionNoticeDto? Notice { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        OwnSuspensionDto? own = await standing.RefreshAsync(HttpContext, cancellationToken);
        Notice = own?.Current;
        ApiFailed = own is null;
    }
}
