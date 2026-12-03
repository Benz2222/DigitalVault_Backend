using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface IProofOfLifeRepository
{
    Task<ProofOfLife?> GetByUserIdAsync(int userId, CancellationToken ct = default);

    Task<ProofOfLife?> GetByUserIdReadOnlyAsync(int userId, CancellationToken ct = default);

    Task<List<ProofOfLife>> GetDueForReminderAsync(
        DateTime reminderCutoffUtc, DateTime cooldownCutoffUtc, int batchSize, CancellationToken ct = default);

    Task<List<ProofOfLife>> GetDueForWarningAsync(DateTime now, int batchSize, CancellationToken ct = default);

    Task<List<ProofOfLife>> GetOverdueForTriggerAsync(DateTime now, int batchSize, CancellationToken ct = default);

    void Add(ProofOfLife proofOfLife);
}
