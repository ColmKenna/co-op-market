namespace CoopMarket.Web.Sessions;

/// <summary>
///     Periodically forgets ended sessions whose cookies have all expired, keeping cleanup off the logout
///     request path and bounded per pass.
/// </summary>
internal sealed class EndedSessionsCleanupService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<EndedSessionsCleanupService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<EndedSessions>()
                    .CleanupExpiredAsync(cancellationToken: stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Failed to clean up expired ended sessions.");
            }
        }
    }
}
