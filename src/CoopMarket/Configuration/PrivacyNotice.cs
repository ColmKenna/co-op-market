namespace CoopMarket.Configuration;

/// <summary>
///     Identifies the text in <c>Pages/Shared/_PrivacyNotice.cshtml</c>. Change the version whenever the
///     text changes, because each consent record names the version that the person agreed to.
/// </summary>
public static class PrivacyNotice
{
    private const string DraftSuffix = "-draft";

    /// <summary>Remove <c>-draft</c> once the text is approved. Until then, only local copies take registrations.</summary>
    public const string Version = "2026-12-25.4-draft";

    public static bool IsDraft => Version.EndsWith(DraftSuffix, StringComparison.Ordinal);
}
