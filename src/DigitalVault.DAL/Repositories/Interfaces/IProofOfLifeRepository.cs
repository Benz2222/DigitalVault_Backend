using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Proof-of-life row of one user. Always scoped by the user id.</summary>
public interface IProofOfLifeRepository
{
    /// <summary>Untracked row of the user, or null when the user never confirmed or saved settings.</summary>
    Task<ProofOfLife?> GetAsync(int userId, CancellationToken ct = default);

    /// <summary>Tracked row of the user, or null.</summary>
    Task<ProofOfLife?> GetForUpdateAsync(int userId, CancellationToken ct = default);

    /// <summary>Tracked row with User navigation loaded, or null.</summary>
    Task<ProofOfLife?> GetByUserIdAsync(int userId, CancellationToken ct = default);

    Task<ProofOfLife?> GetByUserIdReadOnlyAsync(int userId, CancellationToken ct = default);

    Task<List<ProofOfLife>> GetDueForReminderAsync(
        DateTime reminderCutoffUtc, DateTime cooldownCutoffUtc, int batchSize, CancellationToken ct = default);

    Task<List<ProofOfLife>> GetDueForWarningAsync(DateTime now, int batchSize, CancellationToken ct = default);

    Task<List<ProofOfLife>> GetOverdueForTriggerAsync(DateTime now, int batchSize, CancellationToken ct = default);

    /// <summary>Owners (distinct) who have an Active vault but no proof-of-life row yet, oldest owner id first.</summary>
    Task<List<int>> GetOwnerIdsWithActiveVaultAndNoRowAsync(int batchSize, CancellationToken ct = default);

    void Add(ProofOfLife row);
}
