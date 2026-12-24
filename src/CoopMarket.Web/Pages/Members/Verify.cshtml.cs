using System.Net;
using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Members;

[Authorize]
[NotWhileSuspended]
[RequestSizeLimit(MaxRequestBytes)]
public sealed class VerifyModel(CoopMarketApiClient apiClient) : PageModel
{
    // Three photos of 10 MB, and the rest of the form.
    private const long MaxRequestBytes = 31 * 1024 * 1024;

    /// <summary>Made with the form, so that sending it twice makes one submission.</summary>
    [BindProperty] public Guid Id { get; set; }

    [BindProperty] public VerificationKind? Kind { get; set; }
    [BindProperty] public List<IFormFile> Photos { get; set; } = [];

    /// <summary>How the member's verification stands, or null when that couldn't be read.</summary>
    public OwnVerificationDto? Current { get; private set; }

    public string? FullName => User.Identity?.Name;
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // An account without a public name has no profile to verify.
        if (User.FindFirstValue("nickname") is not { Length: > 0 } displayName)
            return RedirectToPage("/Index");

        await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        Id = Guid.NewGuid();
        await LoadAsync(cancellationToken);
        Kind = Current?.Summary is { HasMoved: true } ? VerificationKind.Address : null;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // The API says what is missing.
        ModelState.Clear();
        return await ShowAsync(
            await apiClient.SendEvidenceAsync(Id, Kind, FullName, Photos, cancellationToken), cancellationToken);
    }

    public async Task<IActionResult> OnPostWithdrawAsync(CancellationToken cancellationToken) =>
        await ShowAsync(await apiClient.WithdrawEvidenceAsync(Id, cancellationToken), cancellationToken);

    private async Task<IActionResult> ShowAsync(ApiResult<Done> result, CancellationToken cancellationToken)
    {
        // A conflict means that evidence already waits or was already decided on, which the page then shows.
        if (result.Value is not null || result.Status == HttpStatusCode.Conflict)
            return RedirectToPage();
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        ApiFailed = !ModelState.AddErrors(result);
        await LoadAsync(cancellationToken);
        return Page();
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Current = (await apiClient.GetOwnVerificationAsync(cancellationToken)).Value;
        ApiFailed |= Current is null;
    }
}
