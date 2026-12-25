using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>Tells a suspended member so on every page, with what they still have to see to.</summary>
public sealed class SuspensionNoticeViewComponent(MemberStanding standing, CoopMarketApiClient apiClient) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (await standing.FindSuspensionAsync(HttpContext) is null)
            return Content("");

        RequestSummaryDto[]? current = (await apiClient.GetRequestsAsync(listingId: null, HttpContext.RequestAborted)).Value;
        return View(new SuspensionNotice([.. (current ?? []).Where(request => request.ExchangeStatus == ExchangeStatus.OnLoan || request.HasOpenClaim)]));
    }
}

/// <param name="Loans">What the member has borrowed or lent, and still has to come back or has an open claim.</param>
public sealed record SuspensionNotice(IReadOnlyList<RequestSummaryDto> Loans);
