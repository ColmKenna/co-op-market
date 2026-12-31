using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Email;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Accounts;

/// <summary>
///     Tells people that their account is deleted, and then forgets their address. The account is gone by then, so nobody
///     could ask for the email again. It is therefore kept in the database until it is sent.
/// </summary>
public sealed class DeletionNoticeSender(
    IServiceScopeFactory scopes,
    IEmailTransport transport,
    IOptions<AccountOptions> accounts,
    TimeProvider clock,
    ILogger<DeletionNoticeSender> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(10);

    /// <summary>An address that nothing can be delivered to must not be kept for good.</summary>
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(7);

    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Makes the job send what is waiting without waiting for its next turn.</summary>
    public void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // It is awake already.
        }
    }

    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SendWaitingAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Emails about deleted accounts are waiting to be sent");
            }

            await _wake.WaitAsync(Interval, stoppingToken);
        }
    }

    public async Task SendWaitingAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = clock.GetUtcNow().UtcDateTime;
        List<DeletionNotice> waiting = await db.DeletionNotices.AsNoTracking()
            .Where(notice => notice.DueAtUtc <= now).ToListAsync(cancellationToken);
        foreach (DeletionNotice notice in waiting)
        {
            // Counted from this moment, because the emails before this one may have taken minutes.
            DateTime retryAt = clock.GetUtcNow().UtcDateTime + RetryDelay;
            // Another server may be sending it. Only one of them moves the time.
            IQueryable<DeletionNotice> claimed = db.DeletionNotices.Where(row => row.Id == notice.Id);
            if (await claimed.Where(row => row.DueAtUtc == notice.DueAtUtc).ExecuteUpdateAsync(
                    update => update.SetProperty(row => row.DueAtUtc, retryAt), cancellationToken) == 0)
                continue;

            try
            {
                await transport.SendAsync(Write(notice.Email), cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                if (now < notice.CreatedAtUtc + GiveUpAfter)
                {
                    logger.LogWarning(error, "The email about a deleted account was not sent. It will be tried again.");
                    continue;
                }

                logger.LogError(error, "The email about a deleted account was not sent, and won't be tried again.");
            }

            // Even when the server is stopping: an email that was sent and stays here would be sent again.
            await claimed.ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    private EmailMessage Write(string address)
    {
        string application = accounts.Value.ApplicationName;
        return new EmailMessage(
            address,
            $"Your {application} account is deleted",
            $"""
             As you asked, your {application} account is deleted, and this can't be undone.

             This is the last email you get from us. We delete your address once it is sent. You can create a new account with the same address at any time.
             """);
    }
}
