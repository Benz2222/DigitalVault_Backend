using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>An executor assignment of a vault (name only: no email or phone).</summary>
public sealed record ExecutorAssignmentRow(
    int AssignmentId,
    int ExecutorId,
    string ExecutorName,
    ExecutorAssignmentMethod Method,
    ExecutorAssignmentStatus Status,
    DateTime AssignedAt,
    DateTime? RespondedAt,
    DateTime? EndedAt);

/// <summary>A handover request on a vault of the owner (no documents).</summary>
public sealed record OwnerHandoverRow(
    int RequestId,
    int VaultId,
    string VaultName,
    HandoverRequestType RequestType,
    HandoverRequestStatus Status,
    DateTime InitiatedAt,
    DateTime? SubmittedAt,
    DateTime? CompletedAt);

/// <summary>Read-only views of executor/handover data for the Owner. The workflow tables are written by the handover module, not here.</summary>
public interface IOwnerHandoverRepository
{
    /// <summary>Every assignment of the vault, newest first. The caller must have checked that the vault belongs to the owner.</summary>
    Task<IReadOnlyList<ExecutorAssignmentRow>> GetExecutorAssignmentsAsync(int vaultId, CancellationToken ct = default);

    Task<PagedRows<OwnerHandoverRow>> GetOwnerRequestsPageAsync(int ownerId, int page, int pageSize, CancellationToken ct = default);

    /// <summary>True when any vault of the owner has a handover request that is still in flight.</summary>
    Task<bool> HasOpenHandoverAsync(int ownerId, CancellationToken ct = default);
}
