using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

internal enum MutationForbiddenBehavior
{
    RedirectToAccessDenied,
    Forbid
}

internal sealed record MutationReloadOptions
{
    public required Func<IActionResult> OnSuccess { get; init; }
    public required Func<Task<IActionResult>> ReloadAsync { get; init; }
    public Action<bool, bool>? OnFailure { get; init; }
    public bool ClearModelState { get; init; }
    public bool AddValidationErrors { get; init; } = true;
    public MutationForbiddenBehavior ForbiddenBehavior { get; init; } = MutationForbiddenBehavior.RedirectToAccessDenied;
}

internal sealed record MutationRedirectOptions<T>
    where T : class
{
    public required string SuccessMessage { get; init; }
    public required Func<Task> ReloadAsync { get; init; }
    public required Action<bool> SetApiFailed { get; init; }
    public object? RouteValues { get; init; }
    public string? ConflictMessage { get; init; }
    public string? NotFoundMessage { get; init; }
    public bool AddValidationErrors { get; init; }
    public Action? BeforeReload { get; init; }
    public Func<ApiResult<T>, bool>? HandleValidationErrors { get; init; }
    public MutationForbiddenBehavior ForbiddenBehavior { get; init; } = MutationForbiddenBehavior.RedirectToAccessDenied;
}

internal sealed record FormPostOptions(string SuccessMessage, string ConflictMessage, object? RouteValues = null)
{
    public string WarningKey { get; init; } = "Warning";
    public object? ConflictRouteValues { get; init; }
    public string? FailureMessage { get; init; }
    public Action<bool>? SetFailed { get; init; }
}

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
        MutationReloadOptions options)
        where T : class
    {
        if (result.Value is not null)
            return options.OnSuccess();

        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return ForbiddenResult(page, options.ForbiddenBehavior);

        if (options.ClearModelState)
            page.ModelState.Clear();

        IActionResult reloaded = await options.ReloadAsync();
        bool isConflict = result.Status == HttpStatusCode.Conflict;
        bool hasValidationErrors = options.AddValidationErrors && page.ModelState.AddErrors(result);
        bool apiFailed = !hasValidationErrors && result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        options.OnFailure?.Invoke(isConflict, apiFailed);
        return reloaded;
    }

    /// <summary>
    /// Handles a POST mutation result that flashes a <c>TempData</c> message and redirects on success,
    /// conflict, or not-found, redirects on 403 Forbidden, or reloads the page on validation/API failure.
    /// </summary>
    public static async Task<IActionResult> FinishMutationAsync<T>(
        this PageModel page,
        ApiResult<T> result,
        MutationRedirectOptions<T> options)
        where T : class
    {
        if (result.Value is not null)
        {
            page.TempData["StatusMessage"] = options.SuccessMessage;
            return page.RedirectToPage(options.RouteValues);
        }

        if (result.Status == HttpStatusCode.Forbidden)
            return ForbiddenResult(page, options.ForbiddenBehavior);

        if (FindRedirectErrorMessage(result.Status, options) is { } errorMessage)
        {
            page.TempData["ErrorMessage"] = errorMessage;
            return page.RedirectToPage(options.RouteValues);
        }

        options.BeforeReload?.Invoke();
        bool hasValidationErrors = TryAddValidationErrors(page, result, options);
        options.SetApiFailed(!hasValidationErrors);
        await options.ReloadAsync();
        return page.Page();
    }

    /// <summary>Returns null when the caller should redisplay the form with validation errors.</summary>
    public static IActionResult? FinishFormPost<T>(this PageModel page, ApiResult<T> result, FormPostOptions options)
        where T : class
    {
        if (result.Status == HttpStatusCode.Forbidden)
            return page.Forbid();
        if (result.Status == HttpStatusCode.Conflict)
        {
            page.TempData[options.WarningKey] = options.ConflictMessage;
            return page.RedirectToPage(options.ConflictRouteValues ?? options.RouteValues);
        }
        if (result.Value is not null)
        {
            page.TempData["StatusMessage"] = options.SuccessMessage;
            return page.RedirectToPage(options.RouteValues);
        }

        bool failed = !page.ModelState.AddErrors(result);
        options.SetFailed?.Invoke(failed);
        if (failed && options.FailureMessage is { } message)
            page.ModelState.AddModelError("", message);
        return null;
    }

    private static IActionResult ForbiddenResult(PageModel page, MutationForbiddenBehavior behavior) =>
        behavior == MutationForbiddenBehavior.Forbid
            ? page.Forbid()
            : page.RedirectToPage("/Account/AccessDenied");

    private static string? FindRedirectErrorMessage<T>(HttpStatusCode? status, MutationRedirectOptions<T> options)
        where T : class =>
        status switch
        {
            HttpStatusCode.Conflict => options.ConflictMessage,
            HttpStatusCode.NotFound => options.NotFoundMessage,
            _ => null
        };

    private static bool TryAddValidationErrors<T>(PageModel page, ApiResult<T> result, MutationRedirectOptions<T> options)
        where T : class =>
        options.HandleValidationErrors is not null
            ? options.HandleValidationErrors(result)
            : options.AddValidationErrors && page.ModelState.AddErrors(result);
}
