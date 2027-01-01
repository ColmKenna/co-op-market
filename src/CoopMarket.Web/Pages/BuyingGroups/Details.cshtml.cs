using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.BuyingGroups;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Customer)]
public sealed class DetailsModel(CoopMarketApiClient api) : PageModel
{
    public GroupDetailsDto? Details { get; private set; }
    public SearchPageDto? Products { get; private set; }
    [BindProperty(SupportsGet = true)] public int Number { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }

    [BindProperty(SupportsGet = true)] public long? Before { get; set; }
    [BindProperty] public string? Message { get; set; }
    public string? MessageError { get; private set; }

    [BindProperty] public bool ConfirmEarlyTrigger { get; set; }
    [BindProperty] public decimal? EarlyTargetPrice { get; set; }
    [BindProperty] public int? ExtendDays { get; set; } = 7;
    [BindProperty] public decimal? AdjustedTargetPrice { get; set; }
    [BindProperty] public bool ClearTargetPrice { get; set; }

    [BindProperty] public int? CommitQuantity { get; set; }
    [BindProperty] public string? RecipientName { get; set; }
    [BindProperty] public string? Phone { get; set; }
    [BindProperty] public string? AddressLine1 { get; set; }
    [BindProperty] public string? AddressLine2 { get; set; }
    [BindProperty] public string? Town { get; set; }
    [BindProperty] public string? County { get; set; }
    [BindProperty] public string? Postcode { get; set; }

    [BindProperty] public string? DisputeReason { get; set; }
    [BindProperty] public string? DisputeNotes { get; set; }

    public static readonly string[] IrishCounties =
    [
        "Carlow", "Cavan", "Clare", "Cork", "Donegal", "Dublin", "Galway", "Kerry", "Kildare",
        "Kilkenny", "Laois", "Leitrim", "Limerick", "Longford", "Louth", "Mayo", "Meath",
        "Monaghan", "Offaly", "Roscommon", "Sligo", "Tipperary", "Waterford", "Westmeath",
        "Wexford", "Wicklow"
    ];

    public bool EarlyTriggerOpen =>
        ModelState[nameof(ConfirmEarlyTrigger)]?.Errors.Count > 0 ||
        ModelState[nameof(EarlyTargetPrice)]?.Errors.Count > 0;

    public bool ShowPreferenceValidation =>
        ModelState.Any(entry => entry.Value?.Errors.Count > 0 &&
            entry.Key is not (nameof(Message) or nameof(ConfirmEarlyTrigger) or nameof(EarlyTargetPrice)
                or nameof(ExtendDays) or nameof(AdjustedTargetPrice) or nameof(ClearTargetPrice)
                or nameof(CommitQuantity) or nameof(RecipientName) or nameof(Phone)
                or nameof(AddressLine1) or nameof(AddressLine2) or nameof(Town)
                or nameof(County) or nameof(Postcode)
                or nameof(DisputeReason) or nameof(DisputeNotes)));

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        var result = await api.BuyingGroupAsync(id, Before, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        Details = result.Value;
        if (Details?.Commitment is { } commit && HttpMethods.IsGet(Request.Method))
        {
            CommitQuantity ??= commit.Quantity;
            RecipientName ??= commit.RecipientName;
            Phone ??= commit.Phone;
            AddressLine1 ??= commit.AddressLine1;
            AddressLine2 ??= commit.AddressLine2;
            Town ??= commit.Town;
            County ??= commit.County;
            Postcode ??= commit.Postcode;
        }
        if (Details is { Open: true, Group: { IsMember: true, ProductId: null } group })
        {
            Number = PageNumberClamp.Clamp(Number);
            var products = await api.GroupProductsAsync(Q, group.CategoryId, Number, token);
            Products = products.Value;
            ModelState.AddErrors(products);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostMessageAsync(Guid id, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(Message) || Message.Length > 2000)
            ModelState.AddModelError(nameof(Message), "Enter a message of up to 2,000 characters.");
        else
        {
            var result = await api.PostGroupMessageAsync(id, Message, token);
            if (result.Status == HttpStatusCode.Forbidden)
                return Forbid();
            if (result.Value is not null)
                return RedirectToPage("Details", null, new { id }, "messages");
            MessageError = result.Status == HttpStatusCode.Conflict
                ? "This group is now read-only. Your message was not posted."
                : "We couldn't confirm your message. Check the conversation before trying again.";
        }
        return await OnGetAsync(id, token);
    }

    public async Task<IActionResult> OnPostJoinAsync(Guid id, CancellationToken token) =>
        Finish(id, await api.JoinBuyingGroupAsync(id, null, token), "You joined the group.");

    public async Task<IActionResult> OnPostTriggerEarlyAsync(Guid id, CancellationToken token)
    {
        if (!ConfirmEarlyTrigger)
            ModelState.AddModelError(nameof(ConfirmEarlyTrigger),
                "Confirm that you understand starting early reduces negotiating power.");
        if (EarlyTargetPrice is { } price && !IsValidTargetPrice(price))
            ModelState.AddModelError(nameof(EarlyTargetPrice),
                "Enter a positive euro target price with up to two decimal places.");
        if (EarlyTriggerOpen)
            return await OnGetAsync(id, token);

        var result = await api.TriggerBulkPurchaseRequestAsync(
            id, new TriggerBulkRequestInput(ConfirmEarlyTrigger, EarlyTargetPrice), token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
        {
            TempData["GroupStatus"] = "Bulk purchase request sent to eligible sellers.";
            return RedirectToPage("Details", null, new { id }, "bulk-request");
        }
        if (MapValidationError(result, "confirmed", nameof(ConfirmEarlyTrigger)) ||
            MapValidationError(result, "targetPrice", nameof(EarlyTargetPrice)))
            return await OnGetAsync(id, token);
        TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
            ? "An early bulk purchase request can only be sent while forming with at least 2 members."
            : "Unable to send the bulk purchase request. Try again.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostExtendDeadlineAsync(Guid id, CancellationToken token)
    {
        if (ExtendDays is null or < 1 or > 30)
        {
            ModelState.AddModelError(nameof(ExtendDays), "Choose a deadline extension from 1 to 30 days.");
            return await OnGetAsync(id, token);
        }
        var result = await api.ReopenBulkPurchaseRequestAsync(
            id, new ReopenBulkRequestInput(ExtendDays: ExtendDays), token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
        {
            TempData["GroupStatus"] = "Seller response deadline extended.";
            return RedirectToPage("Details", null, new { id }, "bulk-request");
        }
        if (MapValidationError(result, "extendDays", nameof(ExtendDays)))
            return await OnGetAsync(id, token);
        TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
            ? "This bulk purchase request cannot be reopened right now."
            : "Unable to extend the deadline. Try again.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAdjustTargetPriceAsync(Guid id, CancellationToken token)
    {
        if (ClearTargetPrice && AdjustedTargetPrice.HasValue)
            ModelState.AddModelError(nameof(AdjustedTargetPrice), "Choose either a new target price or removing it.");
        else if (!ClearTargetPrice && AdjustedTargetPrice is not { } price)
            ModelState.AddModelError(nameof(AdjustedTargetPrice), "Enter a new target price or choose to remove it.");
        else if (!ClearTargetPrice && !IsValidTargetPrice(AdjustedTargetPrice!.Value))
            ModelState.AddModelError(nameof(AdjustedTargetPrice),
                "Enter a positive euro target price with up to two decimal places.");
        if (ModelState[nameof(AdjustedTargetPrice)]?.Errors.Count > 0)
            return await OnGetAsync(id, token);

        var result = await api.ReopenBulkPurchaseRequestAsync(
            id,
            new ReopenBulkRequestInput(
                ExtendDays: 7,
                TargetPrice: ClearTargetPrice ? null : AdjustedTargetPrice,
                ClearTargetPrice: ClearTargetPrice),
            token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
        {
            TempData["GroupStatus"] = "Target price updated and request reopened.";
            return RedirectToPage("Details", null, new { id }, "bulk-request");
        }
        if (MapValidationError(result, "targetPrice", nameof(AdjustedTargetPrice)))
            return await OnGetAsync(id, token);
        TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
            ? "This bulk purchase request cannot be updated right now."
            : "Unable to update the target price. Try again.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDissolveAsync(Guid id, CancellationToken token)
    {
        var result = await api.DissolveBuyingGroupAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupStatus"] = "The buying group has been dissolved.";
        else
            TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
                ? "Self-service dissolution is unavailable once negotiations start. Contact platform support."
                : "Unable to dissolve this group. Try again.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostOpenVotingAsync(Guid id, CancellationToken token)
    {
        var result = await api.OpenGroupVotingAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupStatus"] = "Voting is now open on seller offers.";
        else
            TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
                ? "Voting cannot be opened right now."
                : "Unable to open voting. Try again.";
        return RedirectToPage("Details", null, new { id }, "bulk-request");
    }

    public async Task<IActionResult> OnPostVoteAsync(Guid id, Guid offerId, CancellationToken token)
    {
        if (offerId == Guid.Empty)
            return BadRequest();
        var result = await api.VoteGroupOfferAsync(id, new VoteOfferInput(offerId), token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupStatus"] = "Your vote has been recorded.";
        else
            TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
                ? "Voting is closed."
                : "Unable to record your vote. Try again.";
        return RedirectToPage("Details", null, new { id }, "bulk-request");
    }

    public async Task<IActionResult> OnPostRespondSingleOfferAsync(Guid id, Guid offerId, bool accept, CancellationToken token)
    {
        if (offerId == Guid.Empty)
            return BadRequest();
        var result = await api.VoteGroupOfferAsync(id, new VoteOfferInput(offerId, accept), token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupStatus"] = accept ? "You accepted this offer." : "You rejected this offer.";
        else
            TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
                ? "The 48-hour review window is closed."
                : "Unable to save your response. Try again.";
        return RedirectToPage("Details", null, new { id }, "bulk-request");
    }

    public async Task<IActionResult> OnPostCommitAsync(Guid id, CancellationToken token)
    {
        if (CommitQuantity is null or < 1 or > 100_000)
            ModelState.AddModelError(nameof(CommitQuantity), "Enter a quantity from 1 to 100,000.");
        if (string.IsNullOrWhiteSpace(RecipientName))
            ModelState.AddModelError(nameof(RecipientName), "Enter the recipient name.");
        if (string.IsNullOrWhiteSpace(Phone))
            ModelState.AddModelError(nameof(Phone), "Enter a phone number.");
        if (string.IsNullOrWhiteSpace(AddressLine1))
            ModelState.AddModelError(nameof(AddressLine1), "Enter the first line of the delivery address.");
        if (string.IsNullOrWhiteSpace(Town))
            ModelState.AddModelError(nameof(Town), "Enter the town or village.");
        if (string.IsNullOrWhiteSpace(County) || !IrishCounties.Contains(County))
            ModelState.AddModelError(nameof(County), "Choose a valid county.");
        if (ModelState.Any(e => e.Value?.Errors.Count > 0 &&
            e.Key is nameof(CommitQuantity) or nameof(RecipientName) or nameof(Phone)
                or nameof(AddressLine1) or nameof(AddressLine2) or nameof(Town)
                or nameof(County) or nameof(Postcode)))
            return await OnGetAsync(id, token);

        var result = await api.ConfirmGroupCommitmentAsync(
            id,
            new ConfirmCommitmentInput(
                CommitQuantity!.Value, RecipientName, Phone, AddressLine1, AddressLine2, Town, County, Postcode),
            token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
        {
            TempData["GroupStatus"] = "Your binding commitment has been recorded.";
            return RedirectToPage("Details", null, new { id }, "commitment");
        }
        bool mapped = false;
        mapped |= MapValidationError(result, "quantity", nameof(CommitQuantity));
        mapped |= MapValidationError(result, "recipientName", nameof(RecipientName));
        mapped |= MapValidationError(result, "phone", nameof(Phone));
        mapped |= MapValidationError(result, "line1", nameof(AddressLine1));
        mapped |= MapValidationError(result, "line2", nameof(AddressLine2));
        mapped |= MapValidationError(result, "town", nameof(Town));
        mapped |= MapValidationError(result, "county", nameof(County));
        mapped |= MapValidationError(result, "postcode", nameof(Postcode));
        if (mapped)
            return await OnGetAsync(id, token);

        TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
            ? "The commitment window is closed."
            : "Unable to save your commitment. Try again.";
        return RedirectToPage("Details", null, new { id }, "commitment");
    }

    public async Task<IActionResult> OnPostShortfallDecisionAsync(Guid id, string decision, CancellationToken token)
    {
        var result = await api.GroupShortfallDecisionAsync(id, decision, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupStatus"] = "Your shortfall decision has been recorded.";
        else
            TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
                ? "This shortfall cannot be updated right now."
                : "Unable to save your decision. Try again.";
        return RedirectToPage("Details", null, new { id }, "commitment");
    }

    public async Task<IActionResult> OnPostConfirmReceiptAsync(Guid id, CancellationToken token)
    {
        var result = await api.ConfirmGroupOrderReceiptAsync(id, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupStatus"] = "Receipt confirmed for your portion of the group order.";
        else
            TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
                ? "Receipt cannot be confirmed right now."
                : "Unable to confirm receipt. Try again.";
        return RedirectToPage("Details", null, new { id }, "group-order");
    }

    public async Task<IActionResult> OnPostRaiseDisputeAsync(Guid id, CancellationToken token)
    {
        if (DisputeReason is not ("Damaged" or "Incomplete" or "Missing"))
            ModelState.AddModelError(nameof(DisputeReason), "Choose Damaged, Incomplete, or Missing.");
        if (string.IsNullOrWhiteSpace(DisputeNotes) || DisputeNotes.Trim().Length > 1000)
            ModelState.AddModelError(nameof(DisputeNotes), "Describe the issue in up to 1,000 characters.");
        if (ModelState[nameof(DisputeReason)]?.Errors.Count > 0 || ModelState[nameof(DisputeNotes)]?.Errors.Count > 0)
            return await OnGetAsync(id, token);

        var result = await api.RaiseGroupOrderDisputeAsync(
            id, new RaiseGroupOrderDisputeInput(DisputeReason!, DisputeNotes!.Trim()), token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
        {
            TempData["GroupStatus"] = "Your dispute has been logged and the seller was notified.";
            return RedirectToPage("Details", null, new { id }, "group-order");
        }
        if (MapValidationError(result, "reason", nameof(DisputeReason)) ||
            MapValidationError(result, "notes", nameof(DisputeNotes)))
            return await OnGetAsync(id, token);
        TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
            ? "The 14-day dispute window has closed."
            : "Unable to log your dispute. Try again.";
        return RedirectToPage("Details", null, new { id }, "group-order");
    }

    public async Task<IActionResult> OnPostPreferenceAsync(Guid id, Guid productId, bool preferred, CancellationToken token)
    {
        if (!ModelState.IsValid || productId == Guid.Empty)
            return BadRequest();
        return Finish(id, await api.SetGroupPreferenceAsync(id, productId, preferred, token),
            preferred ? "Preference saved." : "Preference removed.");
    }

    private bool MapValidationError(ApiResult<Done> result, string apiKey, string propertyName)
    {
        if (result.Errors is null || !result.Errors.TryGetValue(apiKey, out string[]? messages) || messages.Length == 0)
            return false;
        foreach (string message in messages)
            ModelState.AddModelError(propertyName, message);
        return true;
    }

    private static bool IsValidTargetPrice(decimal amount) =>
        amount is > 0 and <= 9999999999.99m && decimal.Round(amount, 2) == amount;

    private IActionResult Finish(Guid id, ApiResult<Done> result, string success)
    {
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not null)
            TempData["GroupStatus"] = success;
        else
            TempData["GroupError"] = result.Status == HttpStatusCode.Conflict
                ? "This group is no longer accepting new members or preferences." : "Unable to update this group. Try again.";
        return RedirectToPage(new { id, Number, Q });
    }
}
