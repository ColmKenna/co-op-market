using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Pages.Orders;

public sealed partial class DetailsModel
{
    [BindProperty] public string? ExpectedOn { get; set; }
    [BindProperty] public string? Courier { get; set; }
    [BindProperty] public string? Tracking { get; set; }
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public bool ConfirmSending { get; set; }

    public Task<IActionResult> OnPostPrepareAsync(Guid id, CancellationToken token) =>
        MoveAsync(id, new OrderProgressInput(OrderStatus.Processing), "The buyer knows that you are preparing the order.", token);

    public Task<IActionResult> OnPostSendAsync(Guid id, CancellationToken token)
    {
        // Enter in one of the fields sends the form without opening the confirmation.
        if (!ConfirmSending)
            ModelState.AddModelError(nameof(ConfirmSending), "Confirm that you understand you cannot cancel this order afterwards.");
        return MoveAsync(
            id, new OrderProgressInput(OrderStatus.Dispatched, ExpectedOn, Courier, Tracking), "Saved. The buyer can see it on their order.",
            token);
    }

    public Task<IActionResult> OnPostDeliverAsync(Guid id, CancellationToken token) =>
        MoveAsync(id, new OrderProgressInput(OrderStatus.Delivered), "Saved. The buyer has 14 days to say that something is wrong. After that, the order completes by itself.", token);

    public Task<IActionResult> OnPostCancelAsync(Guid id, CancellationToken token) =>
        MoveAsync(
            id, new OrderProgressInput(OrderStatus.Cancelled, Reason: Reason),
            "The order is cancelled, its invoice is void, and the products are for sale again.", token);
}
