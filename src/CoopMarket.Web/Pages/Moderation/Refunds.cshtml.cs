using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Moderation;

/// <summary>Refunds that Stripe couldn't make, for moderators. The API refuses anyone else.</summary>
[Authorize]
public sealed class RefundsModel(CoopMarketApiClient apiClient) : PageModel
{
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public FailedRefundsDto? Queue { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>Whether someone else dealt with the refund before the moderator's click.</summary>
    public bool HasChanged { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = PageNumberClamp.Clamp(PageNumber);
        ApiResult<FailedRefundsDto> result = await apiClient.GetFailedRefundsAsync(PageNumber, cancellationToken);
        Queue = result.Value;
        ApiFailed |= Queue is null;
        return result.Status == HttpStatusCode.Forbidden ? RedirectToPage("/Account/AccessDenied") : Page();
    }

    public async Task<IActionResult> OnPostRetryAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(await apiClient.RetryRefundAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostSettleAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(await apiClient.SettleRefundAsync(id, cancellationToken), cancellationToken);

    private Task<IActionResult> FinishAsync(ApiResult<Done> result, CancellationToken cancellationToken) =>
        this.FinishMutationAsync(
            result,
            new MutationReloadOptions
            {
                OnSuccess = () => RedirectToPage(),
                ReloadAsync = () => OnGetAsync(cancellationToken),
                OnFailure = (isConflict, apiFailed) =>
                {
                    HasChanged = isConflict;
                    ApiFailed |= apiFailed;
                }
            });
}
