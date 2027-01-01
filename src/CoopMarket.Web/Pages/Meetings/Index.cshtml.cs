using System.Net;
using System.Text.Json;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Meetings;

[Authorize]
[RequireCommerceRole(CommerceRole.Salesperson, CommerceRole.Retailer)]
public sealed class IndexModel(
    CoopMarketApiClient api, ActiveCommerceSession commerceSession, TimeProvider clock) : PageModel
{
    public CommerceRole ActiveRole { get; private set; }
    public MeetingsViewDto? MeetingsView { get; private set; }
    public MeetingRetailerDto[] Retailers { get; private set; } = [];
    public MeetingProductOptionDto[] WholesalerProducts { get; private set; } = [];
    public ProductOutreachDto[] OutreachMessages { get; private set; } = [];
    public string? ConflictWarning { get; private set; }

    [BindProperty(SupportsGet = true)] public Guid? WholesalerId { get; set; }

    [BindProperty] public Guid SelectedWholesalerId { get; set; }
    [BindProperty] public Guid SelectedRetailerId { get; set; }
    [BindProperty] public string? ProposedStart { get; set; }
    [BindProperty] public int DurationMinutes { get; set; } = 30;
    [BindProperty] public string LocationType { get; set; } = "InPerson";
    [BindProperty] public string? Agenda { get; set; }
    [BindProperty] public Guid[] SelectedProductIds { get; set; } = [];
    [BindProperty] public bool ConfirmConflict { get; set; }

    public DateTimeOffset DefaultStart => clock.GetUtcNow().AddDays(1);

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        await LoadAsync(token);
        if (SelectedWholesalerId == Guid.Empty && WholesalerId is { } qid)
            SelectedWholesalerId = qid;
        return Page();
    }

    public async Task<IActionResult> OnPostSendAsync(CancellationToken token)
    {
        if (!DateTime.TryParse(ProposedStart, out DateTime parsedLocal))
        {
            ModelState.AddModelError(nameof(ProposedStart), "Enter a valid future date and time.");
        }
        else
        {
            DateTimeOffset proposedUtc = new DateTimeOffset(DateTime.SpecifyKind(parsedLocal, DateTimeKind.Utc));
            if (proposedUtc <= clock.GetUtcNow())
                ModelState.AddModelError(nameof(ProposedStart), "Choose a future date and time.");
        }

        if (SelectedProductIds.Length > 3)
            ModelState.AddModelError(nameof(SelectedProductIds), "Attach up to 3 product references.");

        if (!ModelState.IsValid)
        {
            await LoadAsync(token);
            return Page();
        }

        DateTime parsed = DateTime.Parse(ProposedStart!);
        DateTimeOffset startUtc = new DateTimeOffset(DateTime.SpecifyKind(parsed, DateTimeKind.Utc));
        var input = new SendMeetingRequestInput(
            SelectedWholesalerId,
            SelectedRetailerId,
            startUtc,
            DurationMinutes,
            LocationType,
            Agenda?.Trim() ?? "",
            [.. SelectedProductIds.Where(id => id != Guid.Empty).Distinct()],
            ConfirmConflict);

        ApiResult<string> result = await api.SendMeetingRequestAsync(input, token);
        if (result.Status is HttpStatusCode.Created or HttpStatusCode.OK)
        {
            TempData["MeetingStatus"] = "Meeting request sent.";
            return RedirectToPage();
        }

        if (result.Status == HttpStatusCode.Conflict && !string.IsNullOrWhiteSpace(result.Value))
        {
            ConflictWarning = ParseJsonProperty(result.Value, "message") ??
                "This time overlaps an existing confirmed meeting on your calendar. Confirm to proceed anyway.";
            WholesalerId = SelectedWholesalerId;
            await LoadAsync(token);
            return Page();
        }

        if (result.Status == HttpStatusCode.Forbidden)
        {
            TempData["MeetingError"] = "You need an active affiliation with that wholesaler to send a meeting request.";
            return RedirectToPage();
        }

        ModelState.AddErrors(result);
        if (ModelState.IsValid)
            ModelState.AddModelError(string.Empty, "Could not send the meeting request. Please check your details and try again.");
        WholesalerId = SelectedWholesalerId;
        await LoadAsync(token);
        return Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid id, string? reason, CancellationToken token)
    {
        ApiResult<Done> result = await api.CancelMeetingAsync(id, reason, token);
        TempData[result.Status == HttpStatusCode.NoContent ? "MeetingStatus" : "MeetingError"] =
            result.Status == HttpStatusCode.NoContent ? "Meeting request cancelled." : "Could not cancel that meeting request.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAcceptAsync(Guid id, bool confirmConflict, CancellationToken token)
    {
        ApiResult<Done> result = await api.AcceptMeetingAsync(id, confirmConflict, token);
        TempData[result.Status == HttpStatusCode.NoContent ? "MeetingStatus" : "MeetingError"] =
            result.Status == HttpStatusCode.NoContent
                ? "Meeting confirmed and added to your calendar."
                : result.Status == HttpStatusCode.Conflict
                    ? "This meeting conflicts with an existing confirmed meeting or is no longer open."
                    : "Could not accept that meeting request.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeclineAsync(Guid id, string? reason, CancellationToken token)
    {
        ApiResult<Done> result = await api.DeclineMeetingAsync(id, reason, token);
        TempData[result.Status == HttpStatusCode.NoContent ? "MeetingStatus" : "MeetingError"] =
            result.Status == HttpStatusCode.NoContent ? "Meeting request declined." : "Could not decline that meeting request.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRescheduleAsync(
        Guid id, string? alternativeStart, int? durationMinutes, CancellationToken token)
    {
        if (!DateTime.TryParse(alternativeStart, out DateTime parsedLocal))
        {
            TempData["MeetingError"] = "Enter a valid future date and time to reschedule.";
            return RedirectToPage();
        }

        DateTimeOffset proposedUtc = new DateTimeOffset(DateTime.SpecifyKind(parsedLocal, DateTimeKind.Utc));
        if (proposedUtc <= clock.GetUtcNow())
        {
            TempData["MeetingError"] = "Choose a future date and time to reschedule.";
            return RedirectToPage();
        }

        ApiResult<string> result = await api.RescheduleMeetingAsync(
            id, new RescheduleMeetingInput(proposedUtc, durationMinutes), token);
        if (result.Status == HttpStatusCode.OK)
        {
            string? status = result.Value is null ? null : ParseJsonProperty(result.Value, "status");
            TempData["MeetingStatus"] = string.Equals(status, "Expired", StringComparison.OrdinalIgnoreCase)
                ? "Maximum reschedule rounds reached. The meeting request has expired."
                : "Alternative meeting time proposed.";
        }
        else
        {
            TempData["MeetingError"] = "Could not propose an alternative time for that meeting.";
        }
        return RedirectToPage();
    }

    private async Task LoadAsync(CancellationToken token)
    {
        ActiveRole = (await commerceSession.GetAsync(HttpContext, token))?.ActiveRole ?? CommerceRole.Salesperson;
        ApiResult<MeetingsViewDto> viewResult = await api.GetMeetingsAsync(token);
        MeetingsView = viewResult.Value;
        ApiResult<ProductOutreachPageDto> outreachResult = await api.GetProductOutreachAsync(token);
        OutreachMessages = outreachResult.Value?.Items ?? [];

        if (ActiveRole == CommerceRole.Salesperson && MeetingsView is { HasActiveAffiliation: true } view)
        {
            ApiResult<MeetingRetailerPageDto> retailerResult = await api.GetMeetingRetailersAsync(null, token);
            Retailers = retailerResult.Value?.Items ?? [];

            Guid activeWholesaler = WholesalerId is { } wid && wid != Guid.Empty
                ? wid
                : SelectedWholesalerId != Guid.Empty
                    ? SelectedWholesalerId
                    : view.AffiliatedWholesalers.FirstOrDefault()?.BusinessId ?? Guid.Empty;

            if (activeWholesaler != Guid.Empty)
            {
                SelectedWholesalerId = activeWholesaler;
                ApiResult<MeetingProductOptionPageDto> productResult =
                    await api.GetMeetingWholesalerProductsAsync(activeWholesaler, token);
                WholesalerProducts = productResult.Value?.Items ?? [];
            }
        }
    }

    private static string? ParseJsonProperty(string json, string name)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(name, out JsonElement element) ? element.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
