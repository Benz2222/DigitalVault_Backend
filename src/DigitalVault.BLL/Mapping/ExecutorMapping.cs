using DigitalVault.BLL.DTOs.Executor;
using DigitalVault.DAL.Entities;

namespace DigitalVault.BLL.Mapping;

internal static class ExecutorMapping
{
    public static ExecutorAssignmentDto ToDto(
        this ExecutorAssignment assignment,
        string? vaultName = null,
        int? ownerId = null,
        string? ownerName = null,
        string? executorName = null)
    {
        var resolvedVaultName = vaultName ?? assignment.Vault?.VaultName ?? string.Empty;
        var resolvedOwnerId = ownerId ?? assignment.Vault?.OwnerId ?? 0;
        var resolvedOwnerName = ownerName ?? assignment.Vault?.Owner?.FullName ?? string.Empty;
        var resolvedExecutorName = executorName ?? assignment.Executor?.FullName ?? string.Empty;

        return new ExecutorAssignmentDto(
            assignment.ExecutorAssignmentId,
            assignment.VaultId,
            resolvedVaultName,
            resolvedOwnerId,
            resolvedOwnerName,
            assignment.ExecutorId,
            resolvedExecutorName,
            assignment.Status.ToString(),
            assignment.AssignmentMethod.ToString(),
            assignment.CandidatePoolSize,
            assignment.AssignedByUserId,
            assignment.AssignedAt,
            assignment.AcceptDeadline,
            assignment.RespondedAt,
            assignment.EndedAt,
            assignment.EndReason);
    }
}
