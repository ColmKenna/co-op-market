using System.Threading.Channels;

namespace CoopMarket.Email;

/// <summary>
///     Sends queued emails in the background. The account pages answer without waiting, so neither the
///     response time nor a mail server failure shows whether an address has an account. Queued emails are
///     lost if the application stops, and the user can ask for another.
/// </summary>
public sealed class EmailDeliveryService(
    IEmailTransport transport,
    TimeProvider timeProvider,
    ILogger<EmailDeliveryService> logger) : BackgroundService
{
    private const int MaxAttempts = 3;
    private const int QueueCapacity = 1_000;
    private const int MaxConcurrentDeliveries = 4;
    private const int MaxPendingRetries = 1_000;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly Channel<PendingEmail> _queue = Channel.CreateBounded<PendingEmail>(QueueCapacity);
    private readonly Lock _retryLock = new();
    private readonly HashSet<Task> _pendingRetries = [];

    public void Enqueue(EmailMessage message) => Enqueue(new PendingEmail(message, Attempt: 1));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Task[] workers = new Task[MaxConcurrentDeliveries];
        for (int i = 0; i < workers.Length; i++)
            workers[i] = RunWorkerAsync(stoppingToken);

        try
        {
            await Task.WhenAll(workers);
        }
        finally
        {
            await WaitForPendingRetriesAsync();
        }
    }

    private void Enqueue(PendingEmail pending)
    {
        if (!_queue.Writer.TryWrite(pending))
            logger.LogError("The email queue is full. The email '{Subject}' was not sent.", pending.Message.Subject);
    }

    private async Task RunWorkerAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (PendingEmail pending in _queue.Reader.ReadAllAsync(stoppingToken))
                await DeliverOnceAsync(pending, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task DeliverOnceAsync(PendingEmail pending, CancellationToken stoppingToken)
    {
        try
        {
            await transport.SendAsync(pending.Message, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            if (pending.Attempt >= MaxAttempts)
            {
                logger.LogError(exception, "The email '{Subject}' was not sent after {Attempts} attempts.",
                    pending.Message.Subject, MaxAttempts);
                return;
            }

            logger.LogWarning(exception, "Attempt {Attempt} to send the email '{Subject}' failed.",
                pending.Attempt, pending.Message.Subject);

            ScheduleRetry(
                pending with { Attempt = pending.Attempt + 1 },
                RetryDelay * pending.Attempt,
                stoppingToken);
        }
    }

    private void ScheduleRetry(PendingEmail nextAttempt, TimeSpan delay, CancellationToken stoppingToken)
    {
        if (stoppingToken.IsCancellationRequested)
            return;

        lock (_retryLock)
        {
            if (stoppingToken.IsCancellationRequested)
                return;

            if (_pendingRetries.Count >= MaxPendingRetries)
            {
                logger.LogError("The email queue is full. The email '{Subject}' was not sent.", nextAttempt.Message.Subject);
                return;
            }

            Task retryTask = RetryAfterDelayAsync(nextAttempt, delay, stoppingToken);
            if (!retryTask.IsCompleted)
            {
                _pendingRetries.Add(retryTask);
                _ = retryTask.ContinueWith(
                    static (completedTask, state) => ((EmailDeliveryService)state!).RemovePendingRetry(completedTask),
                    this,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    private async Task RetryAfterDelayAsync(PendingEmail nextAttempt, TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, timeProvider, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        if (!stoppingToken.IsCancellationRequested)
            Enqueue(nextAttempt);
    }

    private void RemovePendingRetry(Task completedTask)
    {
        lock (_retryLock)
            _pendingRetries.Remove(completedTask);
    }

    private async Task WaitForPendingRetriesAsync()
    {
        Task[] pending;
        lock (_retryLock)
            pending = [.. _pendingRetries];

        if (pending.Length > 0)
            await Task.WhenAll(pending);
    }

    private sealed record PendingEmail(EmailMessage Message, int Attempt);
}
