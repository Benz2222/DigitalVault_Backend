using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.API.BackgroundJobs;

/// <summary>
/// Periodically expires overdue executor assignments (the owner is told, no automatic replacement), executor invitations
/// and handover case acceptances. Each step runs in its own scope so one failure does not skip the others.
/// </summary>
public sealed class HandoverTimeoutJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<HandoverTimeoutJob> _logger;
    private readonly TimeSpan _interval;

    public HandoverTimeoutJob(
        IServiceScopeFactory scopeFactory,
        IOptions<HandoverOptions> options,
        ILogger<HandoverTimeoutJob> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = TimeSpan.FromMinutes(Math.Max(1, options.Value.JobPollingIntervalMinutes));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            // Each step has its own scope and try/catch: one failing step must not skip the others.
            await RunStepAsync(
                "expired executor assignment(s)",
                (sp, ct) => sp.GetRequiredService<IExecutorService>().ProcessExpiredAssignmentsAsync(ct),
                stoppingToken);
            await RunStepAsync(
                "expired executor invitation(s)",
                (sp, ct) => sp.GetRequiredService<IInvitationService>().ProcessExpiredAsync(ct),
                stoppingToken);
            await RunStepAsync(
                "expired handover case acceptance(s)",
                (sp, ct) => sp.GetRequiredService<IHandoverService>().ProcessExpiredCaseAcceptancesAsync(ct),
                stoppingToken);
        }
    }

    private async Task RunStepAsync(
        string what, Func<IServiceProvider, CancellationToken, Task<int>> step, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var count = await step(scope.ServiceProvider, stoppingToken);
            if (count > 0)
            {
                _logger.LogInformation("HandoverTimeoutJob processed {Count} {What}.", count, what);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "HandoverTimeoutJob step failed ({What}).", what);
        }
    }
}
