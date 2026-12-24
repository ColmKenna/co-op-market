using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;

namespace CoopMarket.Modules.Refusals;

/// <summary>
///     Records refusals where they all pass: authorization rules, and <c>Forbid()</c> called by a page or an
///     endpoint, end here whatever the sign-in scheme.
/// </summary>
internal sealed class RefusalRecordingAuthenticationService(IAuthenticationService inner, RefusalLog refusals)
    : IAuthenticationService
{
    public async Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
    {
        await refusals.RecordAsync(context);
        await inner.ForbidAsync(context, scheme, properties);
    }

    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
        inner.AuthenticateAsync(context, scheme);

    public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
        inner.ChallengeAsync(context, scheme, properties);

    public Task SignInAsync(
        HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
        inner.SignInAsync(context, scheme, principal, properties);

    public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
        inner.SignOutAsync(context, scheme, properties);
}
