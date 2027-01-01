using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler)]
public sealed class OutOfTerritoryReportModel(CoopMarketApiClient api) : PageModel
{
    public OutOfTerritoryReportDto? Report { get; private set; }

    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        ApiResult<OutOfTerritoryReportDto> result = await api.GetOutOfTerritoryReportAsync(From, To, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Report = result.Value;
        if (Report is not null)
        {
            From ??= Report.FromDate;
            To ??= Report.ToDate;
        }
        return Page();
    }

    public async Task<IActionResult> OnGetExportAsync(CancellationToken token)
    {
        ApiResult<byte[]> result = await api.ExportOutOfTerritoryCsvAsync(From, To, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not { } bytes)
        {
            TempData["ReportError"] = "Unable to export out-of-territory report right now.";
            return RedirectToPage(new { from = From, to = To });
        }
        string name = $"out-of-territory-{(From?.ToString("yyyy-MM-dd") ?? "start")}-to-{(To?.ToString("yyyy-MM-dd") ?? "end")}.csv";
        return File(bytes, "text/csv; charset=utf-8", name);
    }
}
