using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Executor;

namespace DigitalVault.BLL.Interfaces;

public interface IExecutorService
{
    Task<PagedResult<EligibleExecutorDto>> GetEligibleExecutorsAsync(
        int? vaultId, string? search, int page, int pageSize, CancellationToken ct = default);

    Task<ExecutorAssignmentDto> NominateAsync(int vaultId, NominateExecutorRequest request, CancellationToken ct = default);

    Task<VaultExecutorDto> GetVaultExecutorAsync(int vaultId, CancellationToken ct = default);

    Task<VaultExecutorDto> RevokeAsync(int vaultId, CancellationToken ct = default);

    Task<PagedResult<ExecutorAssignmentDto>> GetMyAssignmentsAsync(
        string? status, int page, int pageSize, CancellationToken ct = default);

    Task<ExecutorAssignmentDto> AcceptAssignmentAsync(int assignmentId, CancellationToken ct = default);

    Task<ExecutorAssignmentDto> DeclineAssignmentAsync(
        int assignmentId, DeclineAssignmentRequest request, CancellationToken ct = default);

    Task<int> ProcessExpiredAssignmentsAsync(CancellationToken ct = default);
}
