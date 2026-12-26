using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
public sealed class SwitchRoleModel(ActiveCommerceSession commerceSession) : PageModel
{
    public CommerceRole TargetRole { get; private set; }
    public string ReturnUrl { get; private set; } = "/";
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CommerceRole? role, string? returnUrl, CancellationToken cancellationToken)
    {
        if (role is not { } target)
            return RedirectToPage("/Index");

        ApiResult<ActiveCommerceState> result = await commerceSession.GetResultAsync(HttpContext, cancellationToken);
        if (result.Value is not { } state)
        {
            ApiFailed = true;
            return Page();
        }

        if (!state.Profile.Roles.Contains(target))
            return Forbid();

        TargetRole = target;
        ReturnUrl = SanitizeReturnUrl(returnUrl);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CommerceRole? role, string? returnUrl, CancellationToken cancellationToken)
    {
        if (role is not { } target)
            return Forbid();

        ApiResult<ActiveCommerceState> result = await commerceSession.GetResultAsync(HttpContext, cancellationToken);
        if (result.Value is not { } state)
            return result.Status == System.Net.HttpStatusCode.Forbidden ? Forbid() : RedirectToPage("/Index");

        if (!state.Profile.Roles.Contains(target))
            return Forbid();

        string safeReturnUrl = SanitizeReturnUrl(returnUrl);
        commerceSession.SwitchTo(HttpContext, target, state.ActiveRole, safeReturnUrl, out string? restoredDestination);
        return LocalRedirect(restoredDestination ?? "/");
    }

    private static string SanitizeReturnUrl(string? returnUrl) =>
        ActiveCommerceSession.IsRememberableUrl(returnUrl) ? returnUrl! : "/";
}
