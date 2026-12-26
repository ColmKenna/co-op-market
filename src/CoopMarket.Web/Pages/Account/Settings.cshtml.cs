using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

[Authorize]
public sealed class SettingsModel(
    ActiveCommerceSession commerceSession,
    MemberStanding standing,
    IConfiguration configuration) : PageModel
{
    public string ManageAccountUrl { get; } = AccountServerLinks.ManageAccountUrl(configuration, "/account/settings");
    public bool IsSuspended { get; private set; }
    public bool HasAnyRoles { get; private set; }
    public bool CanManageBusiness { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (User.FindFirstValue("nickname") is not { Length: > 0 })
            return RedirectToPage("/Index");

        Task<SuspensionNoticeDto?> suspensionTask = standing.FindSuspensionAsync(HttpContext);
        Task<ActiveCommerceState?> commerceTask = commerceSession.GetAsync(HttpContext, cancellationToken);
        await Task.WhenAll(suspensionTask, commerceTask);

        IsSuspended = (await suspensionTask) is not null;
        ActiveCommerceState? state = await commerceTask;
        if (state is null)
        {
            ApiFailed = true;
            return Page();
        }

        HasAnyRoles = state.Profile.Roles.Count > 0;
        CanManageBusiness = state.ActiveRole is CommerceRole.Wholesaler or CommerceRole.Retailer;
        return Page();
    }
}
