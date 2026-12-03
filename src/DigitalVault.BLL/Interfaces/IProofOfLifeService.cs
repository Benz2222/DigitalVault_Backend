namespace DigitalVault.BLL.Interfaces;

public interface IProofOfLifeService
{
    Task<int> ProcessDueAsync(CancellationToken ct = default);
}
