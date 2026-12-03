using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Read-only Active asset row; <c>HasSecret</c> never exposes the payload.</summary>
public sealed record AssetListItem(
    int AssetId,
    int VaultId,
    string AssetName,
    string AssetType,
    string? Description,
    bool HasSecret,
    decimal AllocatedPercentage,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    Guid ConcurrencyStamp);

public sealed record AssetNameRow(int AssetId, string AssetName, string AssetType);

/// <summary>Read-only Active allocation joined with the beneficiary's display data.</summary>
public sealed record AllocationRow(
    int AssignmentId,
    int BeneficiaryId,
    string FullName,
    string Email,
    decimal Allocation,
    Guid ConcurrencyStamp);

/// <summary>
/// Assets and their encryption keys. Every query is scoped by vault AND the vault's owner, and only returns Active assets
/// (a revoked asset behaves as if it did not exist).
/// </summary>
public interface IAssetRepository
{
    Task<PagedRows<AssetListItem>> GetPageAsync(int vaultId, int ownerId, int page, int pageSize, CancellationToken ct = default);

    Task<AssetListItem?> GetOwnedAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default);

    /// <summary>The encrypted handover instructions of an owned Active asset (null when none). Kept out of the list projection.</summary>
    Task<byte[]?> GetHandoverInstructionsAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default);

    Task<IReadOnlyList<AllocationRow>> GetActiveAllocationsAsync(int assetId, CancellationToken ct = default);

    /// <summary>Tracked Active asset of the owner in that vault, or null.</summary>
    Task<DigitalAsset?> GetOwnedForUpdateAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked Active assets of the vault, each with its Active allocations loaded.</summary>
    Task<List<DigitalAsset>> GetActiveInVaultForUpdateAsync(int vaultId, CancellationToken ct = default);

    /// <summary>Active assets of the owner's vault (read only), ordered by id.</summary>
    Task<IReadOnlyList<AssetNameRow>> GetActiveNamesAsync(int vaultId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked current (Active) encryption key of the asset, or null.</summary>
    Task<EncryptionKey?> GetActiveKeyAsync(int assetId, CancellationToken ct = default);

    void Add(DigitalAsset asset);

    void AddKey(EncryptionKey key);

    /// <summary>Forces a new concurrency stamp on save, so concurrent writers of the same asset conflict.</summary>
    void Touch(DigitalAsset asset);
}
