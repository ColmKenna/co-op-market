namespace CoopMarket.Api.Modules.Alerts;

/// <summary>
///     Runs a job once a minute while the API runs. Several copies of the API may run it at the same moment, so the job
///     must be safe to repeat.
/// </summary>
internal sealed class EveryMinute(
    IServiceScopeFactory scopeFactory, TimeProvider clock, ILogger<EveryMinute> logger,
    Func<IServiceProvider, CancellationToken, Task> job)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                await job(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "A job failed and runs again in a minute");
            }
        }
    }
}

internal static class EveryMinuteExtensions
{
    public static void AddEveryMinute(this IServiceCollection services, Func<IServiceProvider, CancellationToken, Task> job) =>
        services.AddSingleton<IHostedService>(provider => ActivatorUtilities.CreateInstance<EveryMinute>(provider, job));
}
