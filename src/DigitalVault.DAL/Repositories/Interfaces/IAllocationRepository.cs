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

public interface IAllocationRepository
{
    /// <summary>Active allocations on Active assets of the owner's vault (read only), ordered by asset then allocation id.</summary>
    Task<IReadOnlyList<VaultAllocationRow>> GetActiveInVaultAsync(int vaultId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked Active allocation (with Asset and Beneficiary loaded) on an Active asset of the owner's vault, or null.</summary>
    Task<BeneficiaryAssignment?> GetOwnedForUpdateAsync(int vaultId, int allocationId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked Active allocations of the asset.</summary>
    Task<List<BeneficiaryAssignment>> GetActiveByAssetForUpdateAsync(int assetId, CancellationToken ct = default);

    void Add(BeneficiaryAssignment assignment);
}
