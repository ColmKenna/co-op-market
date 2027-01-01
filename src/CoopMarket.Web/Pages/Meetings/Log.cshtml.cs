using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Meetings;

[Authorize]
[RequireCommerceRole(CommerceRole.Salesperson)]
public sealed class LogModel(CoopMarketApiClient api, TimeProvider clock) : PageModel
{
    public MeetingLogViewDto? LogView { get; private set; }

    [BindProperty] public string? AttendanceOutcome { get; set; }
    [BindProperty] public string? OverallResult { get; set; }
    [BindProperty] public string? Notes { get; set; }
    [BindProperty] public bool OrderPlaced { get; set; }
    [BindProperty] public string? FollowUpTitle { get; set; }
    [BindProperty] public string? FollowUpDue { get; set; }
    [BindProperty] public int FollowUpDurationMinutes { get; set; } = 30;

    public DateTimeOffset DefaultFollowUpDue => clock.GetUtcNow().AddDays(3);

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<MeetingLogViewDto> result = await api.GetMeetingLogAsync(id, token);
        if (result.Status == HttpStatusCode.NotFound) return NotFound();
        if (result.Status == HttpStatusCode.Forbidden) return Forbid();
        LogView = result.Value;
        if (LogView?.Log is { } existing)
        {
            AttendanceOutcome = existing.AttendanceOutcome.ToString();
            OverallResult = existing.OverallResult.ToString();
            Notes = existing.Notes;
            OrderPlaced = existing.OrderPlaced;
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(AttendanceOutcome))
            ModelState.AddModelError(nameof(AttendanceOutcome), "Choose an attendance outcome.");
        if (string.IsNullOrWhiteSpace(OverallResult))
            ModelState.AddModelError(nameof(OverallResult), "Choose an overall result.");

        FollowUpTaskInput[] tasks = [];
        if (!string.IsNullOrWhiteSpace(FollowUpTitle))
        {
            if (!DateTime.TryParse(FollowUpDue, out DateTime parsedDue))
                ModelState.AddModelError(nameof(FollowUpDue), "Enter a valid future date and time for the follow-up task.");
            else
                tasks = [new FollowUpTaskInput(FollowUpTitle.Trim(), new DateTimeOffset(DateTime.SpecifyKind(parsedDue, DateTimeKind.Utc)), FollowUpDurationMinutes)];
        }

        if (!ModelState.IsValid)
        {
            LogView = (await api.GetMeetingLogAsync(id, token)).Value;
            return Page();
        }

        ApiResult<string> result = await api.SaveMeetingLogAsync(
            id,
            new SavePostMeetingLogInput(AttendanceOutcome!, OverallResult!, Notes?.Trim(), OrderPlaced, [], tasks),
            token);
        if (result.Status == HttpStatusCode.OK)
        {
            TempData["LogStatus"] = "Post-meeting log saved.";
            return RedirectToPage(new { id });
        }

        if (result.Status == HttpStatusCode.Conflict)
            TempData["LogError"] = "This post-meeting log is now read-only or the meeting is not ready to log.";
        else if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        else
            ModelState.AddErrors(result);

        LogView = (await api.GetMeetingLogAsync(id, token)).Value;
        return Page();
    }
}
