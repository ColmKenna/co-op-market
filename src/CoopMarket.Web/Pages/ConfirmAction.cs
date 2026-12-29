namespace CoopMarket.Web.Pages;

/// <summary>Model for a two-step native <c>&lt;details class="prompt"&gt;</c> confirmation form rendered by <c>_ConfirmAction.cshtml</c>.</summary>
/// <param name="TriggerText">Label for the disclosure trigger button (<c>&lt;summary&gt;</c>).</param>
/// <param name="Consequence">Plain-language explanation of the permanent effect shown once expanded.</param>
/// <param name="ConfirmText">Label for the final POST submit button inside the disclosure.</param>
/// <param name="Handler">Target Razor Page handler name, or null for the default POST handler.</param>
/// <param name="Page">Optional target Razor Page path for <c>asp-page</c>; defaults to the current page when omitted.</param>
/// <param name="RouteValues">Optional route values passed via <c>asp-all-route-data</c> (for example, <c>id</c>).</param>
/// <param name="HiddenFields">Optional hidden form inputs rendered inside the POST form.</param>
/// <param name="IsPrimary">Whether to style the trigger and confirm buttons with <c>btn-primary</c> instead of <c>btn-secondary</c>.</param>
public sealed record ConfirmAction(
    string TriggerText,
    string Consequence,
    string ConfirmText,
    string? Handler = null,
    string? Page = null,
    IReadOnlyDictionary<string, string>? RouteValues = null,
    IReadOnlyDictionary<string, string?>? HiddenFields = null,
    bool IsPrimary = false)
{
    public string? Context { get; init; }
}
