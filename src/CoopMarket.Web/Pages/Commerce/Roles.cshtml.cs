using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
public sealed class RolesModel(CoopMarketApiClient apiClient, ActiveCommerceSession commerceSession) : PageModel
{
    public static readonly (CommerceRole Role, string Label, string Description)[] AllRoles =
    [
        (CommerceRole.Wholesaler, "Wholesaler", "Supply goods in bulk to retailers and buying groups. Requires a business profile before buyers can find you."),
        (CommerceRole.Retailer, "Retailer", "Buy wholesale stock and sell products to customers. Shares the same business profile as Wholesaler."),
        (CommerceRole.Salesperson, "Salesperson", "Represent wholesalers and work with retailers. Only needs your name — no business profile or VAT number required."),
        (CommerceRole.Customer, "Customer", "Buy from wholesalers and retailers, and join buying groups.")
    ];

    [BindProperty] public List<CommerceRole> SelectedRoles { get; set; } = [];
    [BindProperty] public CommerceRole? DefaultRole { get; set; }
    [BindProperty] public bool ConfirmPermanentRoles { get; set; }

    public IReadOnlyList<CommerceRole> ExistingRoles { get; private set; } = [];
    public CommerceRole? ActiveRole { get; private set; }
    public BusinessProfileDto? Business { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // An account without a public name has no member profile yet.
        if (!User.TryGetDisplayName(out string displayName))
            return RedirectToPage("/Index");

        ApiResult<MemberDto> profile = await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        if (profile.Value is null)
        {
            ApiFailed = true;
            return Page();
        }

        await LoadCommerceAsync(cancellationToken);
        if (ExistingRoles.Count > 0)
            SelectedRoles = [.. ExistingRoles];
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        await LoadCommerceAsync(cancellationToken);
        if (ApiFailed)
            return Page();

        bool isAddingRole = SelectedRoles.Any(role => !ExistingRoles.Contains(role));
        if (isAddingRole && !ConfirmPermanentRoles)
        {
            ModelState.AddModelError(
                nameof(ConfirmPermanentRoles),
                "Confirm that you understand added marketplace roles cannot be removed.");
            return Page();
        }

        ApiResult<CommerceProfileDto> result = await apiClient.SaveCommerceRolesAsync(SelectedRoles, DefaultRole, cancellationToken);
        if (result.Value is { } saved)
            return RedirectAfterRoleSave(saved);

        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        if (!AddRoleValidationErrors(result))
            ApiFailed = true;

        return Page();
    }

    private IActionResult RedirectAfterRoleSave(CommerceProfileDto saved)
    {
        commerceSession.SetInitialRoleIfUnset(HttpContext, saved.DefaultRole);
        if (saved.NeedsBusinessProfile && saved.Business?.IsComplete != true)
        {
            TempData["StatusMessage"] = "Your marketplace roles are saved. Complete your business profile when you're ready so buyers can find you.";
            return RedirectToPage("/Commerce/Business");
        }

        if (saved.Roles.Count == 1 && saved.Roles[0] == CommerceRole.Customer)
        {
            TempData["StatusMessage"] = "Your marketplace roles are saved.";
            return RedirectToPage("/Index");
        }

        TempData["StatusMessage"] = saved.Roles.Contains(CommerceRole.Salesperson) && !saved.NeedsBusinessProfile
            ? "Your marketplace roles are saved. As a salesperson, you only need your name — no business profile or VAT number is required."
            : "Your marketplace roles are saved.";
        return RedirectToPage();
    }

    private bool AddRoleValidationErrors(ApiResult<CommerceProfileDto> result)
    {
        if (result.Status != HttpStatusCode.BadRequest || result.Errors is null)
            return false;

        foreach ((string field, string[] messages) in result.Errors)
        {
            string key = field switch
            {
                "roles" => nameof(SelectedRoles),
                "defaultRole" => nameof(DefaultRole),
                _ => field
            };
            foreach (string message in messages)
                ModelState.AddModelError(key, message);
        }

        return true;
    }

    public static string LabelFor(CommerceRole role) => role switch
    {
        CommerceRole.Wholesaler => "Wholesaler",
        CommerceRole.Retailer => "Retailer",
        CommerceRole.Salesperson => "Salesperson",
        CommerceRole.Customer => "Customer",
        _ => role.ToString()
    };

    private async Task LoadCommerceAsync(CancellationToken cancellationToken)
    {
        ActiveCommerceState? state = await commerceSession.GetAsync(HttpContext, cancellationToken);
        if (state is null)
        {
            ApiFailed = true;
            return;
        }

        ExistingRoles = state.Profile.Roles;
        ActiveRole = state.ActiveRole;
        Business = state.Profile.Business;
        if (HttpMethods.IsGet(Request.Method))
            DefaultRole = state.Profile.DefaultRole;
    }
}
