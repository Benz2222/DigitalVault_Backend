using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

public sealed record ExecutorCandidateSnapshot(
    int UserId,
    string FullName,
    string Email,
    UserStatus Status,
    DateTime? LockedUntil,
    bool HasExecutorRole,
    bool IsVaultOwner,
    bool IsVaultBeneficiary,
    int OpenAssignmentCount,
    bool HasEndedAssignmentOnVault,
    bool HasOpenAssignmentOnVault,
    bool IsAcceptingCases = true,
    int? ProfileMaxActiveCases = null,
    bool IsVerifiedProfessional = true);

public sealed record EligibleExecutorRow(int UserId, string FullName);

public interface IExecutorAssignmentRepository
{
    Task<ExecutorAssignment?> GetOpenByVaultAsync(int vaultId, CancellationToken ct = default);

    Task<ExecutorAssignment?> GetActiveByVaultAsync(int vaultId, CancellationToken ct = default);

    Task<ExecutorAssignment?> GetByIdForExecutorAsync(int assignmentId, int executorUserId, CancellationToken ct = default);

    Task<ExecutorAssignment?> GetOpenByIdForExecutorAsync(int assignmentId, int executorUserId, CancellationToken ct = default);

    Task<(IReadOnlyList<ExecutorAssignment> Items, int TotalCount)> ListByExecutorAsync(
        int executorUserId, ExecutorAssignmentStatus? status, int page, int pageSize, CancellationToken ct = default);

    Task<IReadOnlyList<ExecutorAssignment>> ListByVaultAsync(int vaultId, CancellationToken ct = default);

    Task<IReadOnlyList<ExecutorCandidateSnapshot>> GetEligibleCandidatesAsync(
        int vaultId, int maxActiveCases, DateTime now, CancellationToken ct = default);

    Task<PagedRows<EligibleExecutorRow>> GetEligibleExecutorsPageAsync(
        int ownerId, int? vaultId, int maxActiveCases, DateTime now, string? search, int page, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// Snapshot of one user for one vault. <c>IsVerifiedProfessional</c> is true when the user has an Executor professional
    /// profile verified by an Admin (needed only when a professional is chosen, not for someone who already holds the assignment).
    /// </summary>
    Task<ExecutorCandidateSnapshot?> GetCandidateSnapshotAsync(
        int userId, int vaultId, DateTime now, CancellationToken ct = default);

    Task<List<ExecutorAssignment>> GetExpiredPendingAsync(DateTime now, int batchSize, CancellationToken ct = default);

    void Add(ExecutorAssignment assignment);

    void SetExpectedConcurrencyStamp(ExecutorAssignment assignment, Guid expectedStamp);
}
