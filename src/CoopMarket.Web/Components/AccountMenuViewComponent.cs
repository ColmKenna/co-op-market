using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>Unified top-right account control with role indicator, role switching, profile, settings and sign out.</summary>
public sealed class AccountMenuViewComponent(ActiveCommerceSession commerceSession) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(bool hasForm)
    {
        string identityName = UserClaimsPrincipal.Identity?.Name ?? "Signed in";
        bool hasProfile = UserClaimsPrincipal.FindFirstValue("nickname") is { Length: > 0 };

        if (!hasProfile)
        {
            return View(new AccountMenuModel(
                identityName,
                HasProfile: false,
                MemberId: null,
                ActiveRole: null,
                HasAnyRoles: false,
                OtherRoles: [],
                HasForm: hasForm,
                CurrentUrl: HttpContext.Request.Path + HttpContext.Request.QueryString));
        }

        ActiveCommerceState? state = await commerceSession.GetAsync(HttpContext, HttpContext.RequestAborted);
        CommerceRole? activeRole = state?.ActiveRole;
        IReadOnlyList<CommerceRole> roles = state?.Profile.Roles ?? [];
        CommerceRole[] otherRoles = activeRole is { } current && roles.Count >= 2
            ? [.. roles.Where(role => role != current)]
            : [];

        return View(new AccountMenuModel(
            identityName,
            HasProfile: true,
            MemberId: state?.Profile.MemberId,
            ActiveRole: activeRole,
            HasAnyRoles: roles.Count > 0,
            OtherRoles: otherRoles,
            HasForm: hasForm,
            CurrentUrl: HttpContext.Request.Path + HttpContext.Request.QueryString));
    }
}

public sealed record AccountMenuModel(
    string IdentityName,
    bool HasProfile,
    Guid? MemberId,
    CommerceRole? ActiveRole,
    bool HasAnyRoles,
    IReadOnlyList<CommerceRole> OtherRoles,
    bool HasForm,
    string CurrentUrl)
{
    public string RoleLabel => RoleNavigation.RoleLabel(ActiveRole);
    public string RoleBadgeCssClass => RoleNavigation.RoleBadgeCssClass(ActiveRole);
    public string RoleSubtitle => ActiveRole is { } role ? $"Active role: {RoleNavigation.RoleLabel(role)}" : "Local sharing member";
    public bool CanManageBusiness => ActiveRole is CommerceRole.Wholesaler or CommerceRole.Retailer;
}
