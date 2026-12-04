namespace DigitalVault.BLL.DTOs.Owner;

/// <param name="Fully">Assets whose Active allocations add up to 100%.</param>
/// <param name="Partially">Assets with more than 0% and less than 100% allocated.</param>
/// <param name="Unallocated">Assets without any allocation.</param>
public sealed record AllocationSummaryDto(int Fully, int Partially, int Unallocated);

/// <param name="VaultsWithExecutor">Vaults with a Pending or Active executor assignment.</param>
public sealed record ExecutorSummaryDto(int VaultsWithExecutor, int VaultsWithoutExecutor);

/// <summary>Overview of the Owner's data. Closed (deleted) vaults and their assets are not counted.</summary>
public sealed record OwnerDashboardDto(
    int VaultCount,
    int AssetCount,
    AllocationSummaryDto Allocation,
    int BeneficiaryCount,
    ExecutorSummaryDto Executor,
    int OpenHandoverCases,
    ProofOfLifeDto ProofOfLife);

/// <param name="Code">HAS_ASSETS, ASSETS_FULLY_ALLOCATED, BENEFICIARIES_ACTIVE or HAS_EXECUTOR.</param>
public sealed record ReadinessItemDto(string Code, bool Passed, string Message);

/// <summary>Reference checklist only: nothing is blocked when an item is not passed.</summary>
public sealed record VaultReadinessDto(int VaultId, bool IsReady, IReadOnlyList<ReadinessItemDto> Items);
