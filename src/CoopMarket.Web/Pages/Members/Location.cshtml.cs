using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Members;

[Authorize]
[NotWhileSuspended]
public sealed class LocationModel(CoopMarketApiClient apiClient) : PageModel
{
    [BindProperty] public string? Place { get; set; }

    public IReadOnlyList<string> Places { get; private set; } = [];
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // An account without a public name has no profile to put a location on.
        if (User.FindFirstValue("nickname") is not { Length: > 0 } displayName)
            return RedirectToPage("/Index");

        Place = (await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken)).Value?.Area;
        await LoadPlacesAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        ApiResult<MemberDto> result = await apiClient.SetAreaAsync(Place, cancellationToken);
        if (result.Value is { } member)
            // A check of the old address says little about the new one, so ask for new evidence straight away.
            return member is { Verification.HasMoved: true, IsVerificationPending: false }
                ? RedirectToPage("/Members/Verify")
                : RedirectToPage("/Members/Profile", new { id = member.Id });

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
