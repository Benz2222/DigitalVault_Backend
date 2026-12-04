namespace DigitalVault.BLL.Interfaces;

public interface IProofOfLifeMonitorService
{
    Task<int> ProcessDueAsync(CancellationToken ct = default);
}
