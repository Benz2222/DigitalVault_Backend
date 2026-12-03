using DigitalVault.DAL.Entities;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Selects and assigns an eligible executor via CSPRNG.</summary>
public interface IExecutorSelectionService
{
    Task<ExecutorAssignment> AssignRandomAsync(
        int vaultId, string trigger, int? actorUserId = null, CancellationToken ct = default);

    Task<ExecutorAssignment?> TryAssignRandomAsync(
        int vaultId, string trigger, int? actorUserId = null, CancellationToken ct = default);

    Task<(ExecutorAssignment Assignment, IReadOnlyList<EmailMessage> Emails)> AssignRandomInTransactionAsync(
        int vaultId, string trigger, int? actorUserId = null, CancellationToken ct = default);

    Task<(ExecutorAssignment? Assignment, IReadOnlyList<EmailMessage> Emails)> TryAssignRandomInTransactionAsync(
        int vaultId, string trigger, int? actorUserId = null, CancellationToken ct = default);
}
