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

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        var result = await api.BuyingGroupAsync(id, Before, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        Details = result.Value;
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
        Finish(id, await api.JoinBuyingGroupAsync(id, token), "You joined the group.");

    public async Task<IActionResult> OnPostPreferenceAsync(Guid id, Guid productId, bool preferred, CancellationToken token)
    {
        if (!ModelState.IsValid || productId == Guid.Empty)
            return BadRequest();
        return Finish(id, await api.SetGroupPreferenceAsync(id, productId, preferred, token),
            preferred ? "Preference saved." : "Preference removed.");
    }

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
