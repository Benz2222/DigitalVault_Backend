using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Proof-of-life row of one user. Always scoped by the user id.</summary>
public interface IProofOfLifeRepository
{
    /// <summary>Untracked row of the user, or null when the user never confirmed or saved settings.</summary>
    Task<ProofOfLife?> GetAsync(int userId, CancellationToken ct = default);

    /// <summary>Tracked row of the user, or null.</summary>
    Task<ProofOfLife?> GetForUpdateAsync(int userId, CancellationToken ct = default);

    void Add(ProofOfLife row);
}
