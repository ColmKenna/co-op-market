using CoopMarket.Web.Services;

namespace CoopMarket.Web.Pages.Members;

/// <summary>How a member's own verification stands, for <c>_OwnVerification.cshtml</c>.</summary>
/// <param name="Verification">The member's verification state, or null when it couldn't be read.</param>
/// <param name="ShowLink">Whether to render the link to <c>/Members/Verify</c>.</param>
public sealed record OwnVerificationView(OwnVerificationDto? Verification, bool ShowLink = true);
