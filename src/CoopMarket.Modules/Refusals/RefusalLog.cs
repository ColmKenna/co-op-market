using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CoopMarket.Modules.Refusals;

/// <summary>Keeps a permanent record of each request that someone signed in had no permission to make.</summary>
/// <remarks>
///     <see cref="RefusalRecordingAuthenticationService" /> calls this for every "forbidden" answer. A feature that
///     answers "not found" instead, to hide something, must call it itself.
/// </remarks>
public sealed class RefusalLog(
    RefusalsDbContext db,
    TimeProvider clock,
    IHostEnvironment environment,
    ILogger<RefusalLog> logger)
{
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(5);

    private bool _isRecorded;

    /// <summary>
    ///     Adds one record at most for each request. It never throws, because a request has to be refused even
    ///     when the record can't be saved.
    /// </summary>
    public async Task RecordAsync(HttpContext context)
    {
        // A signed-out visitor has no account to name, and could fill a log that nobody can empty.
        ClaimsPrincipal user = context.User;
        if (_isRecorded || user.Identity?.IsAuthenticated != true)
            return;

        _isRecorded = true;
        var refused = new RefusedRequest
        {
            RefusedAtUtc = clock.GetUtcNow(),
            AccountId = Shorten(
                user.FindFirstValue("sub") ?? user.FindFirstValue("client_id") ?? "", RefusalsDbContext.AccountIdMaxLength),
            Site = Shorten(environment.ApplicationName, RefusalsDbContext.SiteMaxLength),
            Method = Shorten(context.Request.Method, RefusalsDbContext.MethodMaxLength),
            Address = Shorten(
                context.Request.PathBase.Add(context.Request.Path).ToUriComponent(), RefusalsDbContext.AddressMaxLength),
            TraceId = Shorten(
                Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier, RefusalsDbContext.TraceIdMaxLength)
        };

        try
        {
            // Not the request's own token, or closing the connection early would avoid the record.
            using var timeout = new CancellationTokenSource(SaveTimeout);
            db.RefusedRequests.Add(refused);
            await db.SaveChangesAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Could not save the record of a refused request: {Method} {Address} by {AccountId} at {RefusedAtUtc}, trace {TraceId}.",
                refused.Method, refused.Address, refused.AccountId, refused.RefusedAtUtc, refused.TraceId);
        }
    }

    private static string Shorten(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];
}
