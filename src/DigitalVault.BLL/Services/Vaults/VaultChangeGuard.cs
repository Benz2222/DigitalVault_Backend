using DigitalVault.BLL.Exceptions;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Vaults;

/// <summary>"May the Owner change this vault now?" Used inside the transaction of every vault/asset/allocation mutation.</summary>
public sealed class VaultChangeGuard
{
    private readonly IVaultRepository _vaults;

    public VaultChangeGuard(IVaultRepository vaults)
    {
        _vaults = vaults;
    }

    /// <exception cref="ConflictException">Vault is closed/under handover/released, or a handover request is still open.</exception>
    public async Task EnsureEditableAsync(Vault vault, CancellationToken ct)
    {
        // Draft only exists for legacy rows: new vaults are Active immediately.
        if (vault.Status is not (VaultStatus.Active or VaultStatus.Draft))
        {
            throw new ConflictException("The vault is not active, so it cannot be changed.", "VAULT_NOT_EDITABLE");
        }

        if (await _vaults.HasOpenHandoverAsync(vault.VaultId, ct))
        {
            throw new ConflictException("A handover is in progress for this vault, so it cannot be changed.", "HANDOVER_IN_PROGRESS");
        }
    }
}
