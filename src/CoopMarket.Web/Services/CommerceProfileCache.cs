using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Services;

/// <summary>Only the profile is shared between requests. The current role belongs to the browser session.</summary>
public sealed class CommerceProfileCache(
    IMemoryCache memoryCache, IHttpContextAccessor httpContextAccessor, TimeProvider? timeProvider = null)
{
    private readonly ProfileCache<CommerceProfileDto> _profiles =
        new(memoryCache, httpContextAccessor, timeProvider ?? TimeProvider.System, "CommerceProfile:", TimeSpan.FromMinutes(5));

    public Task<ApiResult<CommerceProfileDto>> GetOrFetchAsync(
        Func<CancellationToken, Task<ApiResult<CommerceProfileDto>>> fetch, CancellationToken cancellationToken) =>
        _profiles.GetOrFetchAsync(fetch, cancellationToken);

    public void SetCurrent(CommerceProfileDto profile) => _profiles.SetCurrent(profile);
    public void InvalidateCurrent() => _profiles.InvalidateCurrent();
    public void Invalidate(ClaimsPrincipal user) => _profiles.Invalidate(user);
    public void Invalidate(string subject) => _profiles.Invalidate(subject);
}
