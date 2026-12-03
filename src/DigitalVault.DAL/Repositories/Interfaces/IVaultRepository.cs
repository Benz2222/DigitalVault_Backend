using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface IVaultRepository
{
    Task<Vault?> GetByIdAsync(int vaultId, CancellationToken ct = default);

    Task<Vault?> GetByIdWithOwnerAsync(int vaultId, CancellationToken ct = default);

    Task<Vault?> GetByIdWithAssetsAsync(int vaultId, CancellationToken ct = default);

    Task<Vault?> GetOwnedAsync(int vaultId, int ownerId, CancellationToken ct = default);

    Task<Vault?> GetOwnedWithAssetsAndBeneficiariesAsync(int vaultId, int ownerId, CancellationToken ct = default);

    Task<Vault?> GetOwnedByNameAsync(int ownerId, string vaultName, CancellationToken ct = default);

    Task<(IReadOnlyList<Vault> Items, int TotalCount)> ListByOwnerAsync(int ownerId, int page, int pageSize, CancellationToken ct = default);

    Task<List<Vault>> GetActiveVaultsByOwnerAsync(int ownerId, CancellationToken ct = default);

    Task<bool> HasActiveAssetsWithAllocationsAsync(int vaultId, CancellationToken ct = default);

    Task<List<BeneficiaryAssignment>> GetActiveAllocationsForVaultAsync(int vaultId, CancellationToken ct = default);

    void Add(Vault vault);

    void AddAsset(DigitalAsset asset);

    void AddEncryptionKey(EncryptionKey key);

    void AddBeneficiaryAssignment(BeneficiaryAssignment assignment);

    void TouchConcurrency(Vault vault);

    void SetExpectedConcurrencyStamp(Vault vault, Guid expectedStamp);
}
