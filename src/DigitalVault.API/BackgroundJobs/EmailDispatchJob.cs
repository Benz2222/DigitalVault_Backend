using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Interfaces;

namespace DigitalVault.API.BackgroundJobs;

/// <summary>
/// Sends queued mail (see <see cref="EmailDispatchQueue"/>). Every message is delivered in its own task, so a message that is
/// waiting to be retried never holds up the others; only a few sends run at the same time. A transient failure is retried a
/// limited number of times, a permanent one (<see cref="PermanentEmailFailureException"/>) is dropped at once. The loop ends only
/// when the host token is cancelled; on shutdown what is left in the queue is sent within <see cref="DrainTimeout"/> (one
/// attempt each), the rest is lost. Logs never contain an address, a subject, a body or a code.
/// </summary>
public sealed class EmailDispatchJob : BackgroundService
{
    private const int MaxParallelSends = 4;
    private const int MaxInFlight = 100;

    private readonly EmailDispatchQueue _queue;
    private readonly IEmailSender _sender;
    private readonly ILogger<EmailDispatchJob> _logger;
    private readonly SemaphoreSlim _sendSlots = new(MaxParallelSends);

    public EmailDispatchJob(EmailDispatchQueue queue, IEmailSender sender, ILogger<EmailDispatchJob> logger)
    {
        _queue = queue;
        _sender = sender;
        _logger = logger;
    }

    /// <summary>Waits between attempts; the number of entries is the number of retries after the first attempt.</summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)];

    /// <summary>How long shutdown waits for queued and in-flight mail.</summary>
    public TimeSpan DrainTimeout { get; init; } = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var deliveryCts = new CancellationTokenSource(); // cancelled only when the drain time is over
        var inFlight = new HashSet<Task>();
        using var inFlightSlots = new SemaphoreSlim(MaxInFlight);

        try
        {
            await foreach (var message in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                await inFlightSlots.WaitAsync(stoppingToken);
                Start(message, stoppingToken, deliveryCts.Token, inFlight, inFlightSlots);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping: the only way out of the loop.
        }

        // Shutdown: stop accepting, then send what is left (a single attempt each) within a bounded time.
        _queue.Complete();
        deliveryCts.CancelAfter(DrainTimeout);
        while (_queue.Reader.TryRead(out var left))
        {
            await inFlightSlots.WaitAsync(CancellationToken.None);
            Start(left, stoppingToken, deliveryCts.Token, inFlight, inFlightSlots);
        }

        Task[] pending;
        lock (inFlight)
        {
            pending = [.. inFlight];
        }

        try
        {
            await Task.WhenAll(pending).WaitAsync(DrainTimeout);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _logger.LogWarning("Some queued emails were not sent before shutdown.");
        }
    }

    private void Start(EmailMessage message, CancellationToken stopping, CancellationToken delivery,
        HashSet<Task> inFlight, SemaphoreSlim inFlightSlots)
    {
        Task? task = null;
        var started = new TaskCompletionSource();
        task = Task.Run(async () =>
        {
            await started.Task; // `task` is assigned before the body can finish
            try
            {
                await DeliverAsync(message, stopping, delivery);
            }
            catch (Exception ex)
            {
                // Nothing may escape a delivery task; the type only, never the message.
                _logger.LogWarning("An email delivery failed unexpectedly ({ExceptionType}).", ex.GetType().Name);
            }
            finally
            {
                inFlightSlots.Release();
                lock (inFlight)
                {
                    inFlight.Remove(task!);
                }
            }
        }, CancellationToken.None);

        lock (inFlight)
        {
            inFlight.Add(task);
        }

        started.SetResult();
    }

    private async Task DeliverAsync(EmailMessage message, CancellationToken stopping, CancellationToken delivery)
    {
        var attempts = RetryDelays.Count + 1;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                await _sendSlots.WaitAsync(delivery);
                try
                {
                    await _sender.SendAsync(message, delivery);
                }
                finally
                {
                    _sendSlots.Release();
                }

                return;
            }
            catch (PermanentEmailFailureException ex)
            {
                _logger.LogWarning("An email was rejected permanently and will not be retried ({ExceptionType}).",
                    ex.InnerException?.GetType().Name ?? ex.GetType().Name);
                return;
            }
            catch (Exception ex) when (!delivery.IsCancellationRequested)
            {
                // Includes timeouts and OperationCanceledException that did not come from the shutdown deadline.
                if (attempt == attempts || stopping.IsCancellationRequested)
                {
                    _logger.LogWarning("An email could not be delivered after {Attempts} attempt(s) ({ExceptionType}).",
                        attempt, ex.GetType().Name);
                    return;
                }
            }

            if (delivery.IsCancellationRequested)
            {
                return;
            }

            try
            {
                // Outside any send slot, so other mail keeps flowing. Shutdown ends the wait early: the next attempt is the last.
                await Task.Delay(RetryDelays[attempt - 1], stopping);
            }
            catch (OperationCanceledException)
            {
                if (delivery.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }
}
