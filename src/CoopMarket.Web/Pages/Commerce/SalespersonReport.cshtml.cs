using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler)]
public sealed class SalespersonReportModel(CoopMarketApiClient api) : PageModel
{
    public SalespersonDrillDownDto? DrillDown { get; private set; }

    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty] public string? Note { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid salespersonId, CancellationToken token)
    {
        ApiResult<SalespersonDrillDownDto> result = await api.GetSalespersonReportAsync(salespersonId, From, To, token);
        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        DrillDown = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostNoteAsync(Guid salespersonId, CancellationToken token)
    {
        string? text = string.IsNullOrWhiteSpace(Note) ? null : Note.Trim();
        if (text is null)
            ModelState.AddModelError(nameof(Note), "Enter a coaching note.");
        else if (text.Length > 2000)
            ModelState.AddModelError(nameof(Note), "Coaching note must be at most 2,000 characters.");
        if (!ModelState.IsValid)
            return await OnGetAsync(salespersonId, token);

        ApiResult<string> result = await api.AddCoachingNoteAsync(salespersonId, text!, token);
        if (result.Status is HttpStatusCode.Created or HttpStatusCode.OK)
        {
            TempData["NoteStatus"] = "Private coaching note saved.";
            return RedirectToPage(new { salespersonId, from = From, to = To });
        }
        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();

        ModelState.AddErrors(result);
        return await OnGetAsync(salespersonId, token);
    }
}
