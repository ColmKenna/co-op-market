using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Pipeline;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Salesperson)]
public sealed class DetailsModel(CoopMarketApiClient api) : PageModel
{
    public OpportunityDetailDto? Detail { get; private set; }

    [BindProperty] public OpportunityStage NextStage { get; set; }
    [BindProperty] public string? ClosedLostReason { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken token)
    {
        ApiResult<OpportunityDetailDto> result = await api.GetOpportunityDetailAsync(id, token);
        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Detail = result.Value;
        if (Detail is not null)
        {
            NextStage = Detail.Opportunity.Stage;
            ClosedLostReason = Detail.Opportunity.ClosedLostReason;
        }
        return Page();
    }

    public async Task<IActionResult> OnPostStageAsync(Guid id, CancellationToken token)
    {
        if (NextStage == OpportunityStage.ClosedLost && string.IsNullOrWhiteSpace(ClosedLostReason))
            ModelState.AddModelError(nameof(ClosedLostReason), "A reason is required when marking an opportunity Closed Lost.");
        if (!ModelState.IsValid)
            return await OnGetAsync(id, token);

        ApiResult<string> result = await api.ChangeOpportunityStageAsync(
            id, new ChangeOpportunityStageInput(NextStage.ToString(), ClosedLostReason), token);
        if (result.Status == HttpStatusCode.OK)
        {
            TempData["PipelineStatus"] = "Opportunity stage updated.";
            return RedirectToPage(new { id });
        }
        if (result.Status == HttpStatusCode.NotFound)
            return NotFound();
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();

        ModelState.AddErrors(result);
        return await OnGetAsync(id, token);
    }
}
