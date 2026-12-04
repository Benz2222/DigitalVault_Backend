using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Read-only Active allocation with its asset id and the beneficiary's display data.</summary>
public sealed record VaultAllocationRow(
    int AssetId,
    int AssignmentId,
    int BeneficiaryId,
    string FullName,
    string Email,
    decimal Allocation,
    Guid ConcurrencyStamp);

/// <summary>A person with at least one Active allocation in the vault.</summary>
public sealed record VaultBeneficiaryRow(int BeneficiaryId, string FullName, string Email, int AssetCount, decimal TotalPercentage);

public interface IAllocationRepository
{
    /// <summary>People with Active allocations on Active assets of the owner's vault (read only), by name.</summary>
    Task<IReadOnlyList<VaultBeneficiaryRow>> GetBeneficiariesInVaultAsync(int vaultId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked Active allocations of one person on Active assets of the owner's vault (with Asset loaded).</summary>
    Task<List<BeneficiaryAssignment>> GetActiveForBeneficiaryForUpdateAsync(int vaultId, int beneficiaryId, int ownerId, CancellationToken ct = default);

    /// <summary>Active allocations on Active assets of the owner's vault (read only), ordered by asset then allocation id.</summary>
    Task<IReadOnlyList<VaultAllocationRow>> GetActiveInVaultAsync(int vaultId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked Active allocation (with Asset and Beneficiary loaded) on an Active asset of the owner's vault, or null.</summary>
    Task<BeneficiaryAssignment?> GetOwnedForUpdateAsync(int vaultId, int allocationId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked Active allocations of the asset.</summary>
    Task<List<BeneficiaryAssignment>> GetActiveByAssetForUpdateAsync(int assetId, CancellationToken ct = default);

    void Add(BeneficiaryAssignment assignment);
}
