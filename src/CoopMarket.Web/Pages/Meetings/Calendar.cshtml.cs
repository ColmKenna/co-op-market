using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Meetings;

[Authorize]
[RequireCommerceRole(CommerceRole.Salesperson)]
public sealed class CalendarModel(CoopMarketApiClient api, TimeProvider clock) : PageModel
{
    public SalespersonCalendarDto? Calendar { get; private set; }

    [BindProperty(SupportsGet = true)] public string View { get; set; } = "week";
    [BindProperty(SupportsGet = true)] public DateOnly? Date { get; set; }
    [BindProperty(SupportsGet = true)] public string? Region { get; set; }

    [BindProperty] public string? BlockTitle { get; set; }
    [BindProperty] public string? BlockStart { get; set; }
    [BindProperty] public int BlockDurationMinutes { get; set; } = 60;
    [BindProperty] public string? BlockNotes { get; set; }

    public DateOnly EffectiveDate => Date ?? IrishTime.Today(clock);
    public string NormalizedView => string.Equals(View, "month", StringComparison.OrdinalIgnoreCase) ? "month" : "week";
    public DateTimeOffset DefaultBlockStart => clock.GetUtcNow().AddDays(1);

    public DateOnly PreviousDate => NormalizedView == "month"
        ? EffectiveDate.AddMonths(-1)
        : EffectiveDate.AddDays(-7);

    public DateOnly NextDate => NormalizedView == "month"
        ? EffectiveDate.AddMonths(1)
        : EffectiveDate.AddDays(7);

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        await LoadAsync(token);
        return Page();
    }

    public async Task<IActionResult> OnPostBlockAsync(CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(BlockTitle))
            ModelState.AddModelError(nameof(BlockTitle), "Enter a title for the blocked time.");
        if (!DateTime.TryParse(BlockStart, out DateTime parsedLocal))
            ModelState.AddModelError(nameof(BlockStart), "Enter a valid date and time.");
        if (BlockDurationMinutes is < 15 or > 720)
            ModelState.AddModelError(nameof(BlockDurationMinutes), "Choose a duration between 15 and 720 minutes.");

        if (!ModelState.IsValid)
        {
            await LoadAsync(token);
            return Page();
        }

        DateTimeOffset startUtc = new DateTimeOffset(DateTime.SpecifyKind(DateTime.Parse(BlockStart!), DateTimeKind.Utc));
        ApiResult<string> result = await api.CreateBlockedTimeAsync(
            new CreateBlockedTimeInput(BlockTitle!.Trim(), startUtc, BlockDurationMinutes, BlockNotes?.Trim()),
            token);
        if (result.Status is HttpStatusCode.Created or HttpStatusCode.OK)
        {
            TempData["CalendarStatus"] = "Blocked time added to your calendar.";
            return RedirectToPage(new { view = NormalizedView, date = EffectiveDate.ToString("yyyy-MM-dd"), region = Region });
        }

        ModelState.AddErrors(result);
        await LoadAsync(token);
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteBlockAsync(Guid id, CancellationToken token)
    {
        ApiResult<Done> result = await api.DeleteBlockedTimeAsync(id, token);
        TempData[result.Status == HttpStatusCode.NoContent ? "CalendarStatus" : "CalendarError"] =
            result.Status == HttpStatusCode.NoContent ? "Blocked time removed." : "Could not remove that blocked time entry.";
        return RedirectToPage(new { view = NormalizedView, date = EffectiveDate.ToString("yyyy-MM-dd"), region = Region });
    }

    private async Task LoadAsync(CancellationToken token)
    {
        ApiResult<SalespersonCalendarDto> result = await api.GetMeetingCalendarAsync(
            NormalizedView, EffectiveDate, Region, token);
        Calendar = result.Value;
    }
}
