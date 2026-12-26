using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CoopMarket.Web.Services;

/// <summary>Per-session state storing the member's active marketplace role and last page per role.</summary>
public sealed record RoleSessionState(
    string AccountId,
    string SessionId,
    CommerceRole ActiveRole,
    Dictionary<CommerceRole, string> LastReturnUrlByRole);

/// <summary>Stores the active role for the current browser session in a Data-Protected cookie bound to (sub, sid).</summary>
public sealed class RoleSessionCookie(IDataProtectionProvider dataProtection)
{
    public const string CookieName = "CoopMarket.Web.Role";
    public const string ActiveRoleHeader = "X-Active-Role";

    private readonly IDataProtector _protector = dataProtection.CreateProtector("CoopMarket.Web.RoleSession.v1");

    public RoleSessionState? Read(HttpContext context)
    {
        if (context.User.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return null;

        if (!context.Request.Cookies.TryGetValue(CookieName, out string? raw) || string.IsNullOrWhiteSpace(raw))
            return null;

        try
        {
            string json = _protector.Unprotect(raw);
            RoleSessionState? state = JsonSerializer.Deserialize<RoleSessionState>(json);
            if (state is null)
                return null;

            string sessionId = context.User.FindFirstValue("sid") ?? "";
            if (!string.Equals(state.AccountId, accountId, StringComparison.Ordinal) ||
                !string.Equals(state.SessionId, sessionId, StringComparison.Ordinal))
                return null;

            return state;
        }
        catch
        {
            return null;
        }
    }

    public void Write(HttpContext context, RoleSessionState state)
    {
        string protectedValue = _protector.Protect(JsonSerializer.Serialize(state));
        context.Response.Cookies.Append(CookieName, protectedValue, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = context.Request.IsHttps,
            IsEssential = true,
            Path = "/"
        });
    }

    public void Clear(HttpResponse response) =>
        response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
}
