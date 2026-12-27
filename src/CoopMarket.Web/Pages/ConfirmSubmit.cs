namespace CoopMarket.Web.Pages;

/// <summary>Model for an inline <c>&lt;details class="prompt"&gt;</c> submit confirmation inside an input-bearing form, rendered by <c>_ConfirmSubmit.cshtml</c>.</summary>
/// <param name="TriggerText">Label for the disclosure trigger button (<c>&lt;summary&gt;</c>).</param>
/// <param name="Consequence">Plain-language explanation of the permanent effect shown once expanded.</param>
/// <param name="ConfirmText">Label for the final submit button inside the disclosure.</param>
/// <param name="IsPrimary">Whether to style the trigger and confirm buttons with <c>btn-primary</c> instead of <c>btn-secondary</c>.</param>
/// <param name="Open">Whether the disclosure starts expanded (for example, when server validation failed on the confirmation checkbox).</param>
/// <param name="CheckboxName">Optional form field name for a confirmation checkbox (WCAG 2.2 Technique G155).</param>
/// <param name="CheckboxLabel">Optional visible label for the confirmation checkbox when <paramref name="CheckboxName" /> is set.</param>
/// <param name="CheckboxChecked">Whether the confirmation checkbox is currently checked.</param>
public sealed record ConfirmSubmit(
    string TriggerText,
    string Consequence,
    string ConfirmText,
    bool IsPrimary = false,
    bool Open = false,
    string? CheckboxName = null,
    string? CheckboxLabel = null,
    bool CheckboxChecked = false);
