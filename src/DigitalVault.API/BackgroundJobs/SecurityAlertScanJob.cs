using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.API.BackgroundJobs;

/// <summary>Periodically scans recent audit logs for anomalous security patterns (ADM-2).</summary>
public sealed class SecurityAlertScanJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SecurityAlertScanJob> _logger;
    private readonly TimeSpan _interval;

    public SecurityAlertScanJob(
        IServiceScopeFactory scopeFactory,
        IOptions<HandoverOptions> options,
        ILogger<SecurityAlertScanJob> logger)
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
                var governance = scope.ServiceProvider.GetRequiredService<IAdminGovernanceService>();
                var raised = await governance.RunSecurityAlertScanAsync(stoppingToken);
                if (raised > 0)
                {
                    _logger.LogWarning("SecurityAlertScanJob raised {Count} new security alert(s).", raised);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SecurityAlertScanJob iteration failed.");
            }
        }
    }
}
