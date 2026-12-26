using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

[AllowAnonymous]
public sealed class IndexModel(CoopMarketApiClient apiClient, ActiveCommerceSession commerceSession, IConfiguration configuration) : PageModel
{
    /// <summary>Matches the sign-in server's setting, so the button never leads to a page that is turned off.</summary>
    public bool AllowRegistration { get; } = configuration.GetValue<bool>("Accounts:AllowRegistration");

    public MemberDto? Member { get; private set; }
    public CommerceProfileDto? Commerce { get; private set; }
    public CommerceRole? ActiveRole { get; private set; }
    public bool ApiFailed { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        // Accounts that an administrator created have no public name yet, so they get no profile.
        if (User.Identity?.IsAuthenticated != true || User.FindFirstValue("nickname") is not { Length: > 0 } displayName)
            return;

        // Members arrive here after signing in. Asking every time also covers a sign-in while the API was down.
        Member = (await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken)).Value;
        ApiFailed = Member is null;
        if (Member is not null)
        {
            ActiveCommerceState? state = await commerceSession.GetAsync(HttpContext, cancellationToken);
            Commerce = state?.Profile;
            ActiveRole = state?.ActiveRole;
        }
    }
}
