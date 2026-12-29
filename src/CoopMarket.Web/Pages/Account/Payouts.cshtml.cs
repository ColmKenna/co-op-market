using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

/// <summary>How a member gets the money that others pay them. Stripe asks for their details on its own website.</summary>
[Authorize]
public sealed class PayoutsModel(CoopMarketApiClient apiClient) : PageModel
{
    public PayoutsDto? Payouts { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>Whether only Stripe can't be reached.</summary>
    public bool StripeFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await this.EnsureOwnProfileOrFailAsync(apiClient, failed => ApiFailed = failed, cancellationToken) is { } failure)
            return failure;

        Payouts = (await apiClient.GetPayoutsAsync(cancellationToken)).Value;
        ApiFailed = Payouts is null;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        ApiResult<PayoutLinkDto> result = await apiClient.StartPayoutsAsync(cancellationToken);
        return result.Value is { } link ? Redirect(link.Url) : await FinishAsync(result, cancellationToken);
    }

    /// <summary>Where Stripe sends a member whose link was used or is too old, to get a new one.</summary>
    public async Task<IActionResult> OnGetRefreshAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await OnGetAsync(cancellationToken);
        // Any site can send someone here. Only the button on the page may open an account for them.
        return Payouts switch
        {
            null => page,
            { Status: PayoutStatus.NotStarted } => RedirectToPage(),
            _ => await OnPostAsync(cancellationToken)
        };
    }

    /// <summary>Where Stripe sends a member who is done, or who wants to go on later.</summary>
    public async Task<IActionResult> OnGetReturnAsync(CancellationToken cancellationToken) =>
        await FinishAsync(await apiClient.CheckPayoutsAsync(cancellationToken), cancellationToken);

    private Task<IActionResult> FinishAsync<T>(ApiResult<T> result, CancellationToken cancellationToken) where T : class =>
        this.FinishMutationAsync(result, new MutationReloadOptions
        {
            OnSuccess = () => RedirectToPage(),
            ReloadAsync = () => OnGetAsync(cancellationToken),
            OnFailure = (_, _) => StripeFailed = !ApiFailed
        });
}
