using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Meetings;

[Authorize]
[RequireCommerceRole(CommerceRole.Salesperson)]
public sealed class BriefingModel(CoopMarketApiClient api) : PageModel
{
    public MeetingBriefingDto? Briefing { get; private set; }

    [BindProperty] public string? PrivatePrepNotes { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<MeetingBriefingDto> result = await api.GetMeetingBriefingAsync(id, token);
        if (result.Status == HttpStatusCode.NotFound) return NotFound();
        if (result.Status == HttpStatusCode.Forbidden) return Forbid();
        Briefing = result.Value;
        PrivatePrepNotes = Briefing?.PrivatePrepNotes;
        return Page();
    }

    public async Task<IActionResult> OnPostNotesAsync(Guid id, CancellationToken token)
    {
        if (PrivatePrepNotes?.Trim().Length > 1000)
        {
            ModelState.AddModelError(nameof(PrivatePrepNotes), "Private notes must be at most 1,000 characters.");
            Briefing = (await api.GetMeetingBriefingAsync(id, token)).Value;
            return Page();
        }

        ApiResult<Done> result = await api.SavePrivateNotesAsync(id, PrivatePrepNotes?.Trim(), token);
        if (result.Status == HttpStatusCode.NoContent)
        {
            TempData["BriefingStatus"] = "Private preparation notes saved.";
            return RedirectToPage(new { id });
        }

        if (result.Status == HttpStatusCode.Forbidden) return Forbid();
        ModelState.AddErrors(result);
        Briefing = (await api.GetMeetingBriefingAsync(id, token)).Value;
        return Page();
    }
}
