using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

internal static class PageModelApiExtensions
{
    /// <summary>Sets the HTTP status code to 404 or 503 when an API resource could not be loaded.</summary>
    /// <returns>Whether the failure was an API error (503) rather than a missing resource (404).</returns>
    public static bool SetMissingStatus(this PageModel page, HttpStatusCode? status)
    {
        bool apiFailed = status != HttpStatusCode.NotFound;
        page.Response.StatusCode = apiFailed
            ? StatusCodes.Status503ServiceUnavailable
            : StatusCodes.Status404NotFound;
        return apiFailed;
    }

    /// <summary>
    /// Ensures the signed-in member has a display name and an own profile record, returning a redirect to
    /// <c>/Index</c> or a failed page result when either check fails, or <see langword="null"/> when ready.
    /// </summary>
    public static async Task<IActionResult?> EnsureOwnProfileOrFailAsync(
        this PageModel page,
        CoopMarketApiClient apiClient,
        Action<bool> setApiFailed,
        CancellationToken cancellationToken)
    {
        if (!page.User.TryGetDisplayName(out string displayName))
            return page.RedirectToPage("/Index");

        ApiResult<MemberDto> profile = await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        if (profile.Value is null)
        {
            setApiFailed(true);
            return page.Page();
        }

        return null;
    }

    /// <summary>
    /// Handles a POST mutation result: redirects on success or 403 Forbidden, otherwise reloads the page,
    /// adds any validation errors, and reports conflict and unexpected API failure flags.
    /// </summary>
    public static async Task<IActionResult> FinishMutationAsync<T>(
        this PageModel page,
        ApiResult<T> result,
        Func<IActionResult> onSuccess,
        Func<Task<IActionResult>> reloadAsync,
        Action<bool, bool>? onFailure = null,
        bool clearModelState = false,
        bool addValidationErrors = true)
        where T : class
    {
        if (result.Value is not null)
            return onSuccess();

        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return page.RedirectToPage("/Account/AccessDenied");

        if (clearModelState)
            page.ModelState.Clear();

        IActionResult reloaded = await reloadAsync();
        bool isConflict = result.Status == HttpStatusCode.Conflict;
        bool hasValidationErrors = addValidationErrors && page.ModelState.AddErrors(result);
        bool apiFailed = !hasValidationErrors && result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        onFailure?.Invoke(isConflict, apiFailed);
        return reloaded;
    }

    /// <summary>
    /// Handles a POST mutation result that flashes a <c>TempData</c> message and redirects on success,
    /// conflict, or not-found, redirects on 403 Forbidden, or reloads the page on validation/API failure.
    /// </summary>
    public static async Task<IActionResult> FinishMutationAsync<T>(
        this PageModel page,
        ApiResult<T> result,
        string successMessage,
        Func<Task> reloadAsync,
        Action<bool> setApiFailed,
        object? routeValues = null,
        string? conflictMessage = null,
        string? notFoundMessage = null,
        bool addValidationErrors = false,
        Action? beforeReload = null,
        Func<ApiResult<T>, bool>? handleValidationErrors = null)
        where T : class
    {
        if (result.Value is not null)
        {
            page.TempData["StatusMessage"] = successMessage;
            return page.RedirectToPage(routeValues);
        }

        if (result.Status == HttpStatusCode.Forbidden)
            return page.RedirectToPage("/Account/AccessDenied");

        if (result.Status == HttpStatusCode.Conflict && conflictMessage is not null)
        {
            page.TempData["ErrorMessage"] = conflictMessage;
            return page.RedirectToPage(routeValues);
        }

        if (result.Status == HttpStatusCode.NotFound && notFoundMessage is not null)
        {
            page.TempData["ErrorMessage"] = notFoundMessage;
            return page.RedirectToPage(routeValues);
        }

        beforeReload?.Invoke();
        bool hasValidationErrors = handleValidationErrors is not null
            ? handleValidationErrors(result)
            : addValidationErrors && page.ModelState.AddErrors(result);
        setApiFailed(!hasValidationErrors);
        await reloadAsync();
        return page.Page();
    }
}
