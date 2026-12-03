using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.API.BackgroundJobs;

/// <summary>Periodically expires overdue executor assignment invitations and triggers replacement.</summary>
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
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var executorService = scope.ServiceProvider.GetRequiredService<IExecutorService>();
                var expiredAssignments = await executorService.ProcessExpiredAssignmentsAsync(stoppingToken);
                if (expiredAssignments > 0)
                {
                    _logger.LogInformation("HandoverTimeoutJob expired {Count} executor assignment(s).", expiredAssignments);
                }

                var handoverService = scope.ServiceProvider.GetRequiredService<IHandoverService>();
                var expiredCases = await handoverService.ProcessExpiredCaseAcceptancesAsync(stoppingToken);
                if (expiredCases > 0)
                {
                    _logger.LogInformation("HandoverTimeoutJob expired {Count} handover case acceptance(s).", expiredCases);
                }

                var releasedCases = await handoverService.ProcessPendingReleasesAsync(stoppingToken);
                if (releasedCases > 0)
                {
                    _logger.LogInformation("HandoverTimeoutJob released {Count} approved handover case(s) after cooling-off.", releasedCases);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "HandoverTimeoutJob iteration failed.");
            }
        }
    }
}
