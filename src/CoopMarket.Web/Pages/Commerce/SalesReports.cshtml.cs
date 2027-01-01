using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler)]
public sealed class SalesReportsModel(CoopMarketApiClient api) : PageModel
{
    public SalesTeamReportDto? Report { get; private set; }

    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        ApiResult<SalesTeamReportDto> result = await api.GetSalesTeamReportAsync(From, To, token);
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
        ApiResult<byte[]> result = await api.ExportSalesTeamReportCsvAsync(From, To, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Value is not { } bytes)
        {
            TempData["ReportError"] = "Unable to export sales team report right now.";
            return RedirectToPage(new { from = From, to = To });
        }
        string name = $"sales-team-activity-{(From?.ToString("yyyy-MM-dd") ?? "start")}-to-{(To?.ToString("yyyy-MM-dd") ?? "end")}.csv";
        return File(bytes, "text/csv; charset=utf-8", name);
    }
}
