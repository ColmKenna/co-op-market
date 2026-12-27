using System.Net;
using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer)]
public sealed class BusinessModel(CoopMarketApiClient apiClient, ActiveCommerceSession commerceSession) : PageModel
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? ContactEmail { get; set; }
    [BindProperty] public bool IsNotVatRegistered { get; set; }
    [BindProperty] public string? VatNumber { get; set; }
    [BindProperty] public string? AddressLine1 { get; set; }
    [BindProperty] public string? AddressLine2 { get; set; }
    [BindProperty] public string? Place { get; set; }
    [BindProperty] public string? Postcode { get; set; }
    [BindProperty] public string? Phone { get; set; }

    public bool IsComplete { get; private set; }
    public IReadOnlyList<string> MissingFields { get; private set; } = [];
    public IReadOnlyList<string> Places { get; private set; } = [];
    public IReadOnlyList<BusinessChangeDto> Changes { get; private set; } = [];
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (User.FindFirstValue("nickname") is not { Length: > 0 } displayName)
            return RedirectToPage("/Index");

        ApiResult<MemberDto> profile = await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        if (profile.Value is null)
        {
            ApiFailed = true;
            return Page();
        }

        ActiveCommerceState? state = await commerceSession.GetAsync(HttpContext, cancellationToken);
        if (state is null)
        {
            ApiFailed = true;
            return Page();
        }

        PopulateFrom(state.Profile.Business);
        await LoadSupportingDataAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var input = new BusinessProfileInput(
            Name, ContactEmail, IsNotVatRegistered, VatNumber, AddressLine1, AddressLine2, Place, Postcode, Phone);
        ApiResult<BusinessProfileDto> result = await apiClient.SaveBusinessProfileAsync(input, cancellationToken);
        if (result.Value is { } saved)
        {
            TempData["StatusMessage"] = saved.IsComplete
                ? "Business profile saved."
                : "Business profile saved as unfinished.";
            return RedirectToPage();
        }

        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        ApiFailed = !ModelState.AddErrors(result);
        if (result.Status == HttpStatusCode.BadRequest)
        {
            ApiResult<CommerceProfileDto> commerce = await apiClient.GetCommerceProfileAsync(cancellationToken);
            if (commerce.Value?.Business is { } existing)
            {
                IsComplete = existing.IsComplete;
                MissingFields = existing.MissingFields;
            }
            else
            {
                MissingFields = DefaultMissingFields();
            }
        }

        await LoadSupportingDataAsync(cancellationToken);
        return Page();
    }

    public static string DescribeMissing(string field) => field switch
    {
        "name" => "Business name",
        "contactEmail" => "Contact email",
        "vat" => "VAT number, or tick \"I'm not registered for VAT\"",
        "addressLine1" => "Address line 1",
        "place" => "Town or village",
        _ => field
    };

    internal static string[] DefaultMissingFields() => ["name", "contactEmail", "vat", "addressLine1", "place"];

    private void PopulateFrom(BusinessProfileDto? business)
    {
        if (business is null)
        {
            IsComplete = false;
            MissingFields = DefaultMissingFields();
            return;
        }

        Name = business.Name;
        ContactEmail = business.ContactEmail;
        IsNotVatRegistered = business.IsNotVatRegistered;
        VatNumber = business.VatNumber;
        AddressLine1 = business.AddressLine1;
        AddressLine2 = business.AddressLine2;
        Place = business.Place;
        Postcode = business.Postcode;
        Phone = business.Phone;
        IsComplete = business.IsComplete;
        MissingFields = business.MissingFields;
    }

    private async Task LoadSupportingDataAsync(CancellationToken cancellationToken)
    {
        Task<ApiResult<string[]>> placesTask = apiClient.GetPlacesAsync(cancellationToken);
        Task<ApiResult<BusinessChangeDto[]>> changesTask = apiClient.GetBusinessChangesAsync(cancellationToken);
        await Task.WhenAll(placesTask, changesTask);

        string[]? places = (await placesTask).Value;
        ApiFailed |= places is null;
        Places = places ?? [];

        BusinessChangeDto[]? changes = (await changesTask).Value;
        Changes = changes ?? [];
    }
}
