using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.BuyingGroups;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Customer)]
public sealed class NewModel(CoopMarketApiClient api, TimeProvider clock) : PageModel
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Focus { get; set; }
    [BindProperty] public string? Scope { get; set; }
    [BindProperty] public int? TargetSize { get; set; }
    [BindProperty] public DateOnly? Deadline { get; set; }
    [BindProperty] public decimal? TargetPrice { get; set; }
    [BindProperty] public int? Quantity { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public int Number { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public Guid? From { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? CategoryId { get; set; }
    [BindProperty(SupportsGet = true)] public string? InitialScope { get; set; }
    public DateOnly Today { get; } = IrishTime.Today(clock);
    public SearchPageDto? Options { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        Number = PageNumberClamp.Clamp(Number);
        if (HttpMethods.IsGet(Request.Method) && From is { } sourceId && sourceId != Guid.Empty &&
            string.IsNullOrEmpty(Name) && string.IsNullOrEmpty(Focus))
        {
            var source = await api.BuyingGroupAsync(sourceId, null, token);
            if (source.Value?.Group is { } prev)
            {
                Name = prev.Name;
                Focus = prev.ProductId is { } pid ? $"product:{pid}" : $"category:{prev.CategoryId}";
                TargetSize = prev.TargetSize;
                Scope = prev.Scope;
                TargetPrice = prev.TargetPrice;
                Deadline = Today.AddDays(14);
            }
        }
        else if (HttpMethods.IsGet(Request.Method) && CategoryId is { } catId && catId != Guid.Empty &&
                 string.IsNullOrEmpty(Focus))
        {
            Focus = $"category:{catId}";
            if (!string.IsNullOrWhiteSpace(InitialScope) && string.IsNullOrEmpty(Scope))
                Scope = InitialScope;
        }
        var options = await api.GroupProductsAsync(Q, null, Number, token);
        if (options.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Options = options.Value;
        ModelState.AddErrors(options);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken token)
    {
        string[] focus = Focus?.Split(':') ?? [];
        if (focus.Length != 2 || focus[0] is not ("category" or "product") || !Guid.TryParse(focus[1], out Guid id))
        {
            ModelState.AddModelError(nameof(Focus), "Choose a product or category.");
            return await OnGetAsync(token);
        }
        if (!ModelState.IsValid)
            return await OnGetAsync(token);
        var result = await api.CreateBuyingGroupAsync(new CreateGroupInput(Name, focus[0] == "category" ? id : null,
            focus[0] == "product" ? id : null, TargetSize, Scope, Deadline, TargetPrice, Quantity), token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is { } group)
            return RedirectToPage("Details", new { group.Id });
        if (!ModelState.AddErrors(result))
            ModelState.AddModelError("", "The group could not be created. Check My groups before trying again.");
        return await OnGetAsync(token);
    }
}
