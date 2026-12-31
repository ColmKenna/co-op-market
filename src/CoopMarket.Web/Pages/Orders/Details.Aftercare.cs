using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Pages.Orders;

public sealed partial class DetailsModel
{
    /// <summary>Chosen here, so that sending the form twice writes one message.</summary>
    [BindProperty] public Guid MessageId { get; set; }

    [BindProperty] public string? Message { get; set; }

    /// <summary>Chosen here, so that sending the form twice rates once.</summary>
    [BindProperty] public Guid RatingId { get; set; }

    [BindProperty] public int? Stars { get; set; }
    [BindProperty] public string? Text { get; set; }
    [BindProperty] public RatingTopic[] Topics { get; set; } = [];
    [BindProperty] public bool ConfirmRating { get; set; }

    public Task<IActionResult> OnPostReceivedAsync(Guid id, CancellationToken token) =>
        SaveAsync(id, () => api.ConfirmReceiptAsync(id, token), "Thank you. The order is complete.", token);

    public Task<IActionResult> OnPostWriteAsync(Guid id, CancellationToken token) =>
        SaveAsync(
            id, () => api.WriteAboutDisputeAsync(id, MessageId, Message, token), "Your message is sent.", token);

    public Task<IActionResult> OnPostSettledAsync(Guid id, CancellationToken token) =>
        SaveAsync(id, () => api.CloseDisputeAsync(id, token), "The dispute is closed, and the order is complete.", token);

    public Task<IActionResult> OnPostRateAsync(Guid id, CancellationToken token)
    {
        // Enter on one of the topics sends the form without opening the confirmation.
        if (!ConfirmRating)
            ModelState.AddModelError(nameof(ConfirmRating), "Confirm that you understand you can rate this order only once.");
        return SaveAsync(
            id, () => api.RateAsync(id, RatingId, Stars, Text, Topics, token), "Thank you. Your rating is published without your name.",
            token);
    }
}
