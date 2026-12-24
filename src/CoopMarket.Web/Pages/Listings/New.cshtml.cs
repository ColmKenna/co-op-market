using System.Net;
using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Listings;

[Authorize]
[RequestSizeLimit(MaxRequestBytes)]
public sealed class NewModel(CoopMarketApiClient apiClient) : PageModel
{
    // Five photos of 10 MB, and the text.
    private const long MaxRequestBytes = 51 * 1024 * 1024;

    /// <summary>Made with the form, so that sending it twice publishes one listing.</summary>
    [BindProperty] public Guid Id { get; set; }

    [BindProperty] public string? Title { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Place { get; set; }
    [BindProperty] public List<IFormFile> Photos { get; set; } = [];

    public IReadOnlyList<string> Places { get; private set; } = [];
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // An account without a public name has no profile to lend from.
        if (User.FindFirstValue("nickname") is not { Length: > 0 } displayName)
            return RedirectToPage("/Index");

        Id = Guid.NewGuid();
        Place = (await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken)).Value?.Area;
        await LoadPlacesAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        ApiResult<Done> result =
            await apiClient.PublishListingAsync(Id, Title, Description, Place, Photos, cancellationToken);
        if (result.Value is not null)
            return RedirectToPage("/Listings/Details", new { id = Id });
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
