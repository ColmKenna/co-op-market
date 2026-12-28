using System.Net;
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
        ApiResult<OrderDto> result = await api.GetOrderAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status == HttpStatusCode.NotFound || result.Value is { IsYours: false })
            return NotFound();
        Order = result.Value;
        if (WithdrawalId == Guid.Empty)
            WithdrawalId = Guid.NewGuid();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken token)
    {
        ApiResult<Done> result = await api.WithdrawAsync(id, WithdrawalId, Positions, token);
        if (result.Value is not null)
        {
            TempData["StatusMessage"] = "You withdrew from what you chose. We are emailing you a confirmation, and the seller knows.";
            return RedirectToPage("/Orders/Details", new { id });
        }

        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status == HttpStatusCode.Conflict)
        {
            // What was chosen is about how the order was before.
            ModelState.Clear();
            (WithdrawalId, Positions) = (Guid.Empty, []);
        }

        if (!ModelState.AddErrors(result))
            ModelState.AddModelError("", result.Status == HttpStatusCode.Conflict
                ? "The order changed in the meantime. Here is how it stands now."
                : "Unable to save that. Please try again. It counts only once.");
        return await OnGetAsync(id, token);
    }
}
