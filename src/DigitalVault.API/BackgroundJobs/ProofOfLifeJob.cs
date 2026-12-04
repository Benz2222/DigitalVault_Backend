using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.API.BackgroundJobs;

/// <summary>Periodically evaluates Proof-of-Life schedules for reminders, warnings, and dead-man's-switch triggers.</summary>
public sealed class ProofOfLifeJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ProofOfLifeJob> _logger;
    private readonly TimeSpan _interval;

    public ProofOfLifeJob(
        IServiceScopeFactory scopeFactory,
        IOptions<HandoverOptions> options,
        ILogger<ProofOfLifeJob> logger)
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
                var service = scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>();
                var processed = await service.ProcessDueAsync(stoppingToken);
                if (processed > 0)
                {
                    _logger.LogInformation("ProofOfLifeJob processed {Count} due record(s).", processed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ProofOfLifeJob iteration failed.");
            }
        }
    }
}
