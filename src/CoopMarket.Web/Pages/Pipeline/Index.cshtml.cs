using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Pipeline;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Salesperson)]
public sealed class IndexModel(CoopMarketApiClient api) : PageModel
{
    public PipelineBoardDto? Board { get; private set; }
    public MeetingRetailerDto[] Retailers { get; private set; } = [];

    [BindProperty(SupportsGet = true)] public Guid? WholesalerId { get; set; }

    [BindProperty] public Guid NewWholesalerId { get; set; }
    [BindProperty] public Guid NewRetailerId { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        await LoadAsync(token);
        return Page();
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken token)
    {
        if (NewWholesalerId == Guid.Empty)
            ModelState.AddModelError(nameof(NewWholesalerId), "Choose the wholesaler you represent.");
        if (NewRetailerId == Guid.Empty)
            ModelState.AddModelError(nameof(NewRetailerId), "Choose a retailer.");
        if (!ModelState.IsValid)
        {
            await LoadAsync(token);
            return Page();
        }

        ApiResult<string> result = await api.CreateOpportunityAsync(
            new CreateOpportunityInput(NewWholesalerId, NewRetailerId), token);
        if (result.Status is HttpStatusCode.Created or HttpStatusCode.OK)
        {
            TempData["PipelineStatus"] = "Opportunity added in Prospecting stage.";
            return RedirectToPage(new { wholesalerId = WholesalerId });
        }
        if (result.Status == HttpStatusCode.Conflict)
        {
            TempData["PipelineError"] = "An opportunity already exists for that retailer and wholesaler.";
            return RedirectToPage(new { wholesalerId = WholesalerId });
        }
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();

        ModelState.AddErrors(result);
        if (ModelState.IsValid)
            ModelState.AddModelError(string.Empty, "Could not add the opportunity.");
        await LoadAsync(token);
        return Page();
    }

    public async Task<IActionResult> OnPostStageAsync(
        Guid id, string stage, string? closedLostReason, CancellationToken token)
    {
        ApiResult<string> result = await api.ChangeOpportunityStageAsync(
            id, new ChangeOpportunityStageInput(stage, closedLostReason), token);
        if (result.Status == HttpStatusCode.OK)
        {
            TempData["PipelineStatus"] = "Opportunity stage updated.";
        }
        else if (result.Status == HttpStatusCode.BadRequest)
        {
            TempData["PipelineError"] = result.Errors?.Values.FirstOrDefault()?.FirstOrDefault()
                ?? "A reason is required when moving an opportunity to Closed Lost.";
        }
        else
        {
            TempData["PipelineError"] = "Could not update that opportunity stage.";
        }
        return RedirectToPage(new { wholesalerId = WholesalerId });
    }

    private async Task LoadAsync(CancellationToken token)
    {
        Board = (await api.GetPipelineBoardAsync(WholesalerId, token)).Value;
        if (Board is { AffiliatedWholesalers.Length: > 0 })
        {
            Retailers = (await api.GetMeetingRetailersAsync(null, token)).Value?.Items ?? [];
            if (NewWholesalerId == Guid.Empty)
                NewWholesalerId = WholesalerId ?? Board.AffiliatedWholesalers[0].BusinessId;
        }
    }
}
