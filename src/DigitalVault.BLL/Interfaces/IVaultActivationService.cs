using DigitalVault.BLL.DTOs.Vaults;

namespace DigitalVault.BLL.Interfaces;

public interface IVaultActivationService
{
    Task<VaultActivationResultDto> ActivateAsync(int vaultId, CancellationToken ct = default);
}
