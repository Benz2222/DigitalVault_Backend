namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Counts for the Owner's dashboard over vaults that are not Closed.</summary>
public sealed record OwnerDashboardRow(
    int VaultCount,
    int AssetCount,
    int FullyAllocatedAssets,
    int PartiallyAllocatedAssets,
    int UnallocatedAssets,
    int BeneficiaryCount,
    int VaultsWithExecutor,
    int OpenHandoverCases);

public sealed record ReadinessAssetRow(int AssetId, string AssetName, decimal AllocatedPercentage);

/// <summary>Facts for the readiness checklist of one vault (the caller already checked ownership).</summary>
public sealed record VaultReadinessRow(
    IReadOnlyList<ReadinessAssetRow> Assets,
    int BeneficiariesWithoutActiveAccount,
    bool HasExecutor);

/// <summary>Read-only aggregates for the Owner. Always scoped by the owner.</summary>
public interface IOwnerOverviewRepository
{
    Task<OwnerDashboardRow> GetDashboardAsync(int ownerId, CancellationToken ct = default);

    Task<VaultReadinessRow> GetReadinessAsync(int vaultId, int ownerId, CancellationToken ct = default);
}
