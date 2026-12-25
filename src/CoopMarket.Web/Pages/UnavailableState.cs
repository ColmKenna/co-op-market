namespace CoopMarket.Web.Pages;

/// <summary>Full-page unavailable state when the API fails, for <c>_UnavailableState.cshtml</c>.</summary>
/// <param name="Heading">The primary heading for the unavailable state.</param>
/// <param name="RecoveryPage">Optional Razor Page path for a recovery link, such as <c>"/Index"</c>.</param>
/// <param name="RecoveryLinkText">Optional text for the recovery link when <paramref name="RecoveryPage" /> is set.</param>
public sealed record UnavailableState(
    string Heading,
    string? RecoveryPage = null,
    string? RecoveryLinkText = null);
