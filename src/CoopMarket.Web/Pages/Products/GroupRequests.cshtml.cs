using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Products;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer)]
public sealed class GroupRequestsModel(CoopMarketApiClient api, TimeProvider clock) : PageModel
{
    public SellerGroupRequestPageDto? Requests { get; private set; }
    public SellerGroupOrderPageDto? Orders { get; private set; }
    public DateOnly Today { get; } = IrishTime.Today(clock);
    public Guid? FailedRequestId { get; private set; }

    [BindProperty] public Guid RequestId { get; set; }
    [BindProperty] public decimal? UnitPrice { get; set; }
    [BindProperty] public int? MinQuantity { get; set; }
    [BindProperty] public int? MaxQuantity { get; set; }
    [BindProperty] public string? DeliveryTimeline { get; set; }
    [BindProperty] public DateOnly? ExpiryDate { get; set; }
    [BindProperty] public string? Notes { get; set; }
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public Guid OrderId { get; set; }
    [BindProperty] public DateOnly? EstimatedDeliveryDate { get; set; }
    [BindProperty] public string? TrackingReference { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        var requestsTask = api.SellerGroupRequestsAsync(token);
        var ordersTask = api.SellerGroupOrdersAsync(token);
        await Task.WhenAll(requestsTask, ordersTask);
        var result = await requestsTask;
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Requests = result.Value;
        Orders = (await ordersTask).Value;
        return Page();
    }

    public async Task<IActionResult> OnPostOfferAsync(CancellationToken token)
    {
        FailedRequestId = RequestId;
        if (UnitPrice is not { } price || price is <= 0 or > 9999999999.99m || decimal.Round(price, 2) != price)
            ModelState.AddModelError(nameof(UnitPrice), "Enter a positive euro unit price with up to two decimal places.");
        if (MinQuantity is null or < 1 or > 100_000)
            ModelState.AddModelError(nameof(MinQuantity), "Enter a minimum quantity from 1 to 100,000.");
        if (MaxQuantity is null or < 1 or > 100_000 || (MinQuantity.HasValue && MaxQuantity < MinQuantity))
            ModelState.AddModelError(nameof(MaxQuantity), "Enter a maximum quantity greater than or equal to the minimum quantity.");
        if (string.IsNullOrWhiteSpace(DeliveryTimeline) || DeliveryTimeline.Trim().Length > 120)
            ModelState.AddModelError(nameof(DeliveryTimeline), "Enter a delivery timeline of up to 120 characters.");
        if (ExpiryDate is null || ExpiryDate < Today || ExpiryDate > Today.AddDays(180))
            ModelState.AddModelError(nameof(ExpiryDate), "Choose an offer expiry date from today up to 180 days away.");
        if (Notes?.Trim().Length > 1000)
            ModelState.AddModelError(nameof(Notes), "Use up to 1,000 characters for notes.");
        if (!ModelState.IsValid)
            return await OnGetAsync(token);

        var result = await api.SubmitGroupOfferAsync(
            RequestId,
            new SubmitGroupOfferInput(
                UnitPrice!.Value,
                MinQuantity!.Value,
                MaxQuantity!.Value,
                DeliveryTimeline,
                ExpiryDate,
                Notes),
            token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
        {
            TempData["GroupRequestStatus"] = result.Value.Revision > 1
                ? "Your offer has been revised and the buying group was notified."
                : "Your offer has been submitted to the buying group.";
            return RedirectToPage();
        }
        if (result.Errors is not null)
        {
            foreach (var (key, messages) in result.Errors)
                foreach (string message in messages)
                    ModelState.AddModelError(key, message);
            return await OnGetAsync(token);
        }
        TempData["GroupRequestError"] = result.Status == HttpStatusCode.Conflict
            ? "This group purchase request is no longer accepting offers."
            : "Unable to submit your offer. Try again.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeclineAsync(CancellationToken token)
    {
        if (Reason?.Trim().Length > 500)
        {
            FailedRequestId = RequestId;
            ModelState.AddModelError(nameof(Reason), "Use up to 500 characters for a reason.");
            return await OnGetAsync(token);
        }

        var result = await api.DeclineGroupRequestAsync(RequestId, new DeclineGroupRequestInput(Reason), token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupRequestStatus"] = "The group purchase request has been declined and removed from your active queue.";
        else
            TempData["GroupRequestError"] = result.Status == HttpStatusCode.Conflict
                ? "This request can no longer be declined."
                : "Unable to decline this request. Try again.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostShortfallDecisionAsync(string decision, CancellationToken token)
    {
        var result = await api.SellerShortfallDecisionAsync(RequestId, decision, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupRequestStatus"] = "Your MOQ shortfall decision has been saved.";
        else
            TempData["GroupRequestError"] = result.Status == HttpStatusCode.Conflict
                ? "This shortfall cannot be updated right now."
                : "Unable to save your decision. Try again.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUpdateOrderStatusAsync(string status, Guid? manifestId, CancellationToken token)
    {
        var result = await api.UpdateGroupOrderStatusAsync(
            OrderId,
            new UpdateGroupOrderStatusInput(status, manifestId, EstimatedDeliveryDate, TrackingReference),
            token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupRequestStatus"] = $"Group order updated to {status}.";
        else
            TempData["GroupRequestError"] = result.Status == HttpStatusCode.Conflict
                ? "That fulfilment transition is not allowed right now."
                : "Unable to update the group order. Check delivery date and tracking reference.";
        return RedirectToPage();
    }
}
