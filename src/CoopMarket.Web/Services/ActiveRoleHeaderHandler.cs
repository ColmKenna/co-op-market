namespace CoopMarket.Web.Services;

/// <summary>Sends the session's active marketplace role on every outgoing API request.</summary>
public sealed class ActiveRoleHeaderHandler(IHttpContextAccessor httpContextAccessor, RoleSessionCookie cookie)
    : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (httpContextAccessor.HttpContext is { User.Identity.IsAuthenticated: true } context &&
            ActiveCommerceSession.TryGetCurrentRole(context, cookie) is { } activeRole)
        {
            request.Headers.Remove(RoleSessionCookie.ActiveRoleHeader);
            request.Headers.TryAddWithoutValidation(RoleSessionCookie.ActiveRoleHeader, activeRole.ToString());
        }

        return base.SendAsync(request, cancellationToken);
    }
}
