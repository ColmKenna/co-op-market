using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Orders;

/// <summary>Lets a private customer change their mind about products in an order, also while they are suspended.</summary>
[Authorize]
public sealed class WithdrawModel(CoopMarketApiClient api) : PageModel
{
    public OrderDto? Order { get; private set; }

    /// <summary>Chosen here, so that sending the form twice counts once.</summary>
    [BindProperty] public Guid WithdrawalId { get; set; }

    /// <summary>The lines that the buyer doesn't want any more.</summary>
    [BindProperty] public int[] Positions { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        (OrderDto? order, IActionResult? failure) = await this.LoadOwnedOrderAsync(api, id, token);
        if (failure is not null)
            return failure;
        Order = order;
        if (WithdrawalId == Guid.Empty)
            WithdrawalId = Guid.NewGuid();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken token) =>
        await this.FinishOrderMutationAsync(
            await api.WithdrawAsync(id, WithdrawalId, Positions, token),
            onSuccess: () =>
            {
                TempData["StatusMessage"] = "You withdrew from what you chose. We are emailing you a confirmation, and the seller knows.";
                return RedirectToPage("/Orders/Details", new { id });
            },
            reloadAsync: () => OnGetAsync(id, token),
            fallbackErrorMessage: "Unable to save that. Please try again. It counts only once.",
            onConflict: () => (WithdrawalId, Positions) = (Guid.Empty, []));
}
