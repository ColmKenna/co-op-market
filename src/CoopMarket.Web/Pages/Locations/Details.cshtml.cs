using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Locations;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Salesperson, CommerceRole.Wholesaler)]
public sealed class DetailsModel(
    CoopMarketApiClient api, ActiveCommerceSession commerceSession, TimeProvider clock) : PageModel
{
    public CommerceRole ActiveRole { get; private set; }
    public LocationVisitHistoryDto? History { get; private set; }

    [BindProperty] public string? VisitedAt { get; set; }
    [BindProperty] public string Outcome { get; set; } = "NoOrder";
    [BindProperty] public string? Notes { get; set; }
    [BindProperty] public Guid? LinkedOrderId { get; set; }

    public DateTimeOffset DefaultVisitTime => clock.GetUtcNow();

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ActiveRole = (await commerceSession.GetAsync(HttpContext, token))?.ActiveRole ?? CommerceRole.Salesperson;
        ApiResult<LocationVisitHistoryDto> result = await api.GetLocationVisitsAsync(id, token);
        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        History = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostLogVisitAsync(Guid id, CancellationToken token)
    {
        DateTimeOffset? visitedUtc = null;
        if (!string.IsNullOrWhiteSpace(VisitedAt))
        {
            if (DateTime.TryParse(VisitedAt, out DateTime parsed))
                visitedUtc = new DateTimeOffset(DateTime.SpecifyKind(parsed, DateTimeKind.Utc));
            else
                ModelState.AddModelError(nameof(VisitedAt), "Enter a valid visit date and time.");
        }
        if (Notes?.Length > 2000)
            ModelState.AddModelError(nameof(Notes), "Notes must be at most 2,000 characters.");
        if (!ModelState.IsValid)
            return await OnGetAsync(id, token);

        ApiResult<string> result = await api.LogLocationVisitAsync(
            id,
            new LogLocationVisitInput(visitedUtc, Outcome, Notes?.Trim(), LinkedOrderId),
            token);
        if (result.Status is HttpStatusCode.Created or HttpStatusCode.OK)
        {
            TempData["VisitStatus"] = "Visit logged.";
            return RedirectToPage(new { id });
        }
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();

        ModelState.AddErrors(result);
        return await OnGetAsync(id, token);
    }
}
