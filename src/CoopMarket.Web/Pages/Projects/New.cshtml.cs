using System.Net;
using CoopMarket.Web.Pages.Shared;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Projects;

[Authorize]
[NotWhileSuspended]
public sealed class NewModel(CoopMarketApiClient apiClient, TimeProvider clock) : PageModel
{
    private readonly DateOnly _today = IrishTime.Today(clock);

    [BindProperty] public Guid Id { get; set; }
    [BindProperty] public string? Title { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? ProjectDate { get; set; }
    [BindProperty] public string? Place { get; set; }
    [BindProperty] public int? VolunteersNeeded { get; set; }

    public IReadOnlyList<string> Places { get; private set; } = [];
    public bool ApiFailed { get; private set; }

    public DateRangeField ProjectDateField => DateRangeField.WithinOneYear(
        id: "projectDate",
        name: "projectDate",
        label: "Project date",
        validationKey: nameof(ProjectDate),
        value: ProjectDate,
        today: _today);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!User.TryGetDisplayName(out string displayName))
            return RedirectToPage("/Index");

        Id = Guid.NewGuid();
        Place = (await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken)).Value?.Area;
        await LoadPlacesAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var input = new ProjectInput(Title, Description, ProjectDate, Place, VolunteersNeeded);
        ApiResult<Done> result = await apiClient.PublishProjectAsync(Id, input, cancellationToken);
        if (result.Value is not null)
            return RedirectToPage("/Projects/Details", new { id = Id });
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Index");

        ApiFailed = !ModelState.AddErrors(result);
        await LoadPlacesAsync(cancellationToken);
        return Page();
    }

    private async Task LoadPlacesAsync(CancellationToken cancellationToken)
    {
        string[]? places = (await apiClient.GetPlacesAsync(cancellationToken)).Value;
        ApiFailed |= places is null;
        Places = places ?? [];
    }
}
