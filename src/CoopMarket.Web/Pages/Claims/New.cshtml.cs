using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Claims;

/// <summary>For the owner of a lent item that came back damaged, or not at all.</summary>
[Authorize]
[NotWhileSuspended]
[RequestSizeLimit(MaxRequestBytes)]
public sealed class NewModel(CoopMarketApiClient apiClient) : PageModel
{
    // Three photos of 10 MB, and the rest of the form.
    internal const long MaxRequestBytes = 31 * 1024 * 1024;

    /// <summary>The request that led to the loan.</summary>
    [BindProperty(SupportsGet = true)] public Guid Loan { get; set; }

    /// <summary>Made with the form, so that sending it twice makes one claim.</summary>
    [BindProperty] public Guid Id { get; set; }

    [BindProperty] public ClaimKind? Kind { get; set; }
    [BindProperty] public string? Text { get; set; }
    [BindProperty] public string? Wanted { get; set; }
    [BindProperty] public List<IFormFile> Photos { get; set; } = [];

    public RequestDto? Current { get; private set; }

    /// <summary>What the member can claim now.</summary>
    public IReadOnlyList<ClaimKind> Possible { get; private set; } = [];

    public bool ApiFailed { get; private set; }

    /// <summary>Whether the loan changed before the member's click.</summary>
    public bool WasTooLate { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Id = Guid.NewGuid();
        return await LoadAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // The API says what is missing.
        ModelState.Clear();
        ApiResult<Done> result = await apiClient.RaiseClaimAsync(Id, Loan, Kind, Text, Wanted, Photos, cancellationToken);
        if (result.Value is not null)
            return RedirectToPage("/Claims/Details", new { id = Id });
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        IActionResult page = await LoadAsync(cancellationToken);
        WasTooLate = result.Status == HttpStatusCode.Conflict;
        ApiFailed |= !ModelState.AddErrors(result) && result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        return page;
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiResult<RequestDto> request = await apiClient.GetRequestAsync(Loan, cancellationToken);
        if (request.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        // A request that nobody accepted has no exchange.
        ApiResult<ExchangeDto> exchange = await apiClient.GetExchangeAsync(Loan, cancellationToken);
        bool isMissing = request.Status == HttpStatusCode.NotFound || exchange.Status == HttpStatusCode.NotFound;
        ApiFailed = !isMissing && (request.Value is null || exchange.Value is null);
        Current = exchange.Value is null ? null : request.Value;
        Possible = exchange.Value?.PossibleClaims ?? [];
        if (Current is null)
            Response.StatusCode = ApiFailed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound;
        return Page();
    }
}
