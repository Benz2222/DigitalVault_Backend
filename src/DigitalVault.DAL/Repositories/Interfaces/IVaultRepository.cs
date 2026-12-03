using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Read-only vault row with the number of Active assets (no entity is attached to the change tracker).</summary>
public sealed record VaultListItem(
    int VaultId,
    string VaultName,
    string? Description,
    VaultStatus Status,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    Guid ConcurrencyStamp,
    int ActiveAssetCount);

/// <summary>Every query that loads a vault for a user takes the owner id: a vault of someone else is simply not found.</summary>
public interface IVaultRepository
{
    Task<PagedRows<VaultListItem>> GetPageAsync(int ownerId, IReadOnlyCollection<VaultStatus> statuses, int page, int pageSize, CancellationToken ct = default);

    Task<VaultListItem?> GetOwnedAsync(int vaultId, int ownerId, CancellationToken ct = default);

    /// <summary>The encrypted handover instructions of the owner's vault (null when none or not found). Kept out of the list projection.</summary>
    Task<byte[]?> GetHandoverInstructionsAsync(int vaultId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked vault of the owner, or null.</summary>
    Task<Vault?> GetOwnedForUpdateAsync(int vaultId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked vault of the owner with Owner navigation loaded, or null.</summary>
    Task<Vault?> GetOwnedWithOwnerAsync(int vaultId, int ownerId, CancellationToken ct = default);

    Task<Vault?> GetByIdWithOwnerAsync(int vaultId, CancellationToken ct = default);

    Task<Vault?> GetOwnedByNameAsync(int ownerId, string vaultName, CancellationToken ct = default);

    Task<List<Vault>> GetActiveVaultsByOwnerAsync(int ownerId, CancellationToken ct = default);

    Task<List<BeneficiaryAssignment>> GetActiveAllocationsForVaultAsync(int vaultId, CancellationToken ct = default);

    /// <summary>True when the vault has a handover request that is still in flight.</summary>
    Task<bool> HasOpenHandoverAsync(int vaultId, CancellationToken ct = default);

    /// <summary>True when the user holds a Pending/Active executor assignment on the vault (read only).</summary>
    Task<bool> IsOpenExecutorAsync(int vaultId, int userId, CancellationToken ct = default);

    void Add(Vault vault);

    void AddAsset(DigitalAsset asset);

    void AddEncryptionKey(EncryptionKey key);

    void AddBeneficiaryAssignment(BeneficiaryAssignment assignment);

    /// <summary>Forces a new concurrency stamp on save, so concurrent writers of the same vault conflict.</summary>
    void Touch(Vault vault);
}
