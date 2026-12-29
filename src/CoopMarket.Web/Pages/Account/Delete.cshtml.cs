using System.Net;
using System.Security.Claims;
using CoopMarket.Web.Services;
using CoopMarket.Web.Sessions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

/// <summary>
///     Lets members pause or delete their own account, a suspended one too. They sign in again first. The API checks
///     everything again, so this only decides what the page offers.
/// </summary>
[Authorize]
internal sealed class DeleteModel(
    CoopMarketApiClient apiClient,
    EndedSessions endedSessions,
    MemberStanding standing,
    MemberRequests memberRequests,
    TimeProvider clock) : PageModel
{
    public string DisplayName => User.TryGetDisplayName(out string displayName) ? displayName : "";

    /// <summary>What they still have to finish with other members.</summary>
    public IReadOnlyList<RequestSummaryDto> Unfinished { get; private set; } = [];

    /// <summary>Orders, bought or sold, that are still open or not paid for.</summary>
    public IReadOnlyList<OrderSummaryDto> UnfinishedOrders { get; private set; } = [];

    /// <summary>What others paid them and they didn't get yet.</summary>
    public long WaitingCents { get; private set; }

    public PauseNoticeDto? Paused { get; private set; }
    public bool IsStaff { get; private set; }
    public bool IsFresh { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>Whether only the pause or deletion itself failed, so that the buttons are still offered.</summary>
    public bool CanRetry { get; private set; }

    /// <summary>Whether something was still unfinished when they confirmed.</summary>
    public bool WasTooLate { get; private set; }

    /// <summary>Whether they waited too long before they confirmed.</summary>
    public bool SignInExpired { get; private set; }

    public string ActionName { get; private set; } = "deleted";

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // An account without a public name has no profile.
        if (DisplayName.Length == 0)
            return RedirectToPage("/Index");

        Task<ApiResult<RequestSummaryDto[]>> requestsTask = memberRequests.GetAllAsync(cancellationToken);
        Task<ApiResult<AccountDto>> accountTask = apiClient.GetAccountAsync(cancellationToken);
        Task<PauseNoticeDto?> pausedTask = standing.FindPauseAsync(HttpContext);
        Task<ApiResult<OrderSummaryDto[]>> ordersTask = apiClient.GetUnfinishedOrdersAsync(cancellationToken);
        Task<ApiResult<PayoutsDto>> payoutsTask = apiClient.GetPayoutsAsync(cancellationToken);
        await Task.WhenAll(requestsTask, accountTask, pausedTask, ordersTask, payoutsTask);

        RequestSummaryDto[]? requests = (await requestsTask).Value;
        AccountDto? account = (await accountTask).Value;
        Paused = await pausedTask;
        Unfinished = [.. (requests ?? []).Where(request => request.Status == RequestStatus.Accepted)];
        OrderSummaryDto[]? orders = (await ordersTask).Value;
        UnfinishedOrders = orders ?? [];
        PayoutsDto? payouts = (await payoutsTask).Value;
        WaitingCents = payouts?.WaitingCents ?? 0;
        IsStaff = account is { CanModerate: true };
        ApiFailed = requests is null || account is null || orders is null || payouts is null;
        IsFresh = FreshSignIn.IsFresh(User, clock);
        return Page();
    }

    public IActionResult OnPostSignIn() => FreshSignIn.AskFor(Url.Page("/Account/Delete"));

    public Task<IActionResult> OnPostPauseAsync(CancellationToken cancellationToken) =>
        LeaveAsync(
            () => apiClient.PauseAccountAsync(cancellationToken),
            actionName: "paused",
            redirectPage: "/Account/Paused",
            cancellationToken);

    public Task<IActionResult> OnPostAsync(CancellationToken cancellationToken) =>
        LeaveAsync(
            () => apiClient.DeleteAccountAsync(cancellationToken),
            actionName: "deleted",
            redirectPage: "/Account/Deleted",
            cancellationToken);

    private async Task<IActionResult> LeaveAsync(
        Func<Task<ApiResult<Done>>> call, string actionName, string redirectPage, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await call();
        if (result.Value is null)
        {
            IActionResult page = await OnGetAsync(cancellationToken);
            ActionName = actionName;
            WasTooLate = result.Status == HttpStatusCode.Conflict;
            SignInExpired = result.Status == HttpStatusCode.Unauthorized;
            IsFresh &= !SignInExpired;
            CanRetry = !ApiFailed;
            ApiFailed |= result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
            return page;
        }

        standing.Invalidate(User);

        // On every device. The sign-in server's clock set the sign-in time, and may be ahead of this one.
        await endedSessions.EndAllAsync(
            User.FindFirstValue("sub")!, clock.GetUtcNow() + TimeSpan.FromMinutes(1), cancellationToken);
        return SignOut(
            new AuthenticationProperties { RedirectUri = Url.Page(redirectPage) },
            CookieAuthenticationDefaults.AuthenticationScheme,
            OpenIdConnectDefaults.AuthenticationScheme);
    }
}
