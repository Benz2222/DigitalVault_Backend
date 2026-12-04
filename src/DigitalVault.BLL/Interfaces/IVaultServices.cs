using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Vaults;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Vaults of the signed-in Owner. The owner is always the caller (from the token); other owners' vaults do not exist for them (404).</summary>
public interface IVaultService
{
    /// <summary>Closed (deleted) vaults are hidden unless <paramref name="status"/> asks for them.</summary>
    Task<PagedResult<VaultDto>> ListAsync(string? status, int page, int pageSize, CancellationToken ct = default);

    Task<VaultDto> CreateAsync(CreateVaultRequest request, CancellationToken ct = default);

    Task<VaultDetailDto> GetAsync(int vaultId, CancellationToken ct = default);

    /// <exception cref="Exceptions.ConflictException">Vault not editable, handover open, or stale version.</exception>
    Task<VaultDetailDto> UpdateAsync(int vaultId, UpdateVaultRequest request, CancellationToken ct = default);

    /// <summary>Sets or clears (null/empty) the handover instructions; the version must match. Instructions are encrypted.</summary>
    Task<VaultDetailDto> UpdateHandoverInstructionsAsync(int vaultId, UpdateHandoverInstructionsRequest request, CancellationToken ct = default);

    /// <summary>Soft delete: the vault is Closed and its assets, allocations and documents are Revoked.</summary>
    Task DeleteAsync(int vaultId, CancellationToken ct = default);
}

public interface IAssetService
{
    Task<PagedResult<AssetSummaryDto>> ListAsync(int vaultId, int page, int pageSize, CancellationToken ct = default);

    Task<AssetDetailDto> CreateAsync(int vaultId, CreateAssetRequest request, CancellationToken ct = default);

    Task<AssetDetailDto> GetAsync(int vaultId, int assetId, CancellationToken ct = default);

    Task<AssetDetailDto> UpdateAsync(int vaultId, int assetId, UpdateAssetRequest request, CancellationToken ct = default);

    /// <summary>Sets or clears (null/empty) the handover instructions; the version must match. Instructions are encrypted.</summary>
    Task<AssetDetailDto> UpdateHandoverInstructionsAsync(int vaultId, int assetId, UpdateHandoverInstructionsRequest request, CancellationToken ct = default);

    /// <summary>Soft delete: the asset and its Active allocations and documents are Revoked.</summary>
    Task DeleteAsync(int vaultId, int assetId, CancellationToken ct = default);

    /// <summary>Decrypts the secret and writes an audit entry (committed before the secret is returned).</summary>
    Task<AssetSecretDto> GetSecretAsync(int vaultId, int assetId, CancellationToken ct = default);
}

public interface IAllocationService
{
    Task<AllocationDto> CreateAsync(int vaultId, int assetId, AllocationRequest request, CancellationToken ct = default);

    /// <summary>Every Active asset of the vault with its Active allocations (also works for a closed vault: then empty).</summary>
    Task<VaultAllocationsDto> ListAsync(int vaultId, CancellationToken ct = default);

    /// <exception cref="Exceptions.ConflictException">Vault not editable, or stale version.</exception>
    Task<AllocationDto> UpdateAsync(int vaultId, int allocationId, UpdateAllocationRequest request, CancellationToken ct = default);

    /// <summary>Status becomes Revoked; the person keeps the Beneficiary role.</summary>
    Task RevokeAsync(int vaultId, int allocationId, CancellationToken ct = default);

    /// <summary>Adds one person to every Active asset of the vault, all or nothing.</summary>
    Task<IReadOnlyList<VaultAllocationCreatedDto>> CreateForVaultAsync(int vaultId, AllocationRequest request, CancellationToken ct = default);

    /// <summary>People with Active allocations in the vault (404 when it is not the Owner's).</summary>
    Task<IReadOnlyList<VaultBeneficiaryDto>> ListBeneficiariesAsync(int vaultId, CancellationToken ct = default);

    /// <summary>Revokes every Active allocation of that person (user id) in the vault; 404 when there is none. Same edit rules as revoking one allocation.</summary>
    Task RemoveBeneficiaryAsync(int vaultId, int beneficiaryId, CancellationToken ct = default);
}

/// <summary>Documents (PDF, PNG, JPEG, TXT) attached to an asset of the signed-in Owner. They are stored encrypted.</summary>
public interface IDocumentService
{
    /// <exception cref="Exceptions.PayloadTooLargeException">More than 10 MB.</exception>
    /// <exception cref="Exceptions.UnsupportedMediaTypeException">Extension/content not allowed.</exception>
    Task<DocumentDto> UploadAsync(int vaultId, int assetId, UploadDocumentRequest request, CancellationToken ct = default);

    /// <summary>Active documents only; metadata only.</summary>
    Task<IReadOnlyList<DocumentDto>> ListAsync(int vaultId, int assetId, CancellationToken ct = default);

    /// <summary>Decrypts and verifies the file; an audit entry is committed before the bytes are returned.</summary>
    Task<DocumentContentDto> DownloadAsync(int vaultId, int assetId, int documentId, CancellationToken ct = default);

    /// <summary>Soft delete: the document is Revoked, the encrypted blob is kept.</summary>
    Task DeleteAsync(int vaultId, int assetId, int documentId, CancellationToken ct = default);
}
