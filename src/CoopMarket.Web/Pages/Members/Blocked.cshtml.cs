using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Members;

/// <summary>Whom the member blocked.</summary>
[Authorize]
public sealed class BlockedModel(CoopMarketApiClient apiClient) : PageModel
{
    /// <summary>Null when that couldn't be read.</summary>
    public IReadOnlyList<BlockDto>? Blocks { get; private set; }

    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiResult<BlockDto[]> result = await apiClient.GetBlocksAsync(cancellationToken);
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        Blocks = result.Value;
        ApiFailed = Blocks is null;
        return Page();
    }

    public async Task<IActionResult> OnPostUnblockAsync(Guid memberId, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.UnblockAsync(memberId, cancellationToken);
        if (result.Value is not null)
            return RedirectToPage();
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        IActionResult page = await OnGetAsync(cancellationToken);
        ApiFailed = true;
        return page;
    }
}
