using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Read-only document metadata. It deliberately has no storage key or path.</summary>
public sealed record DocumentRow(
    int DocumentId,
    int AssetId,
    string FileName,
    AssetDocumentType DocumentType,
    string FileType,
    long SizeBytes,
    string Sha256,
    DateTime UploadedAt);

/// <summary>
/// Documents of assets. Every query that loads a document for a user is scoped by vault, asset AND the vault's owner, and only
/// returns Active documents of Active assets (a revoked document behaves as if it did not exist).
/// </summary>
public interface IDocumentRepository
{
    Task<IReadOnlyList<DocumentRow>> ListActiveAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default);

    Task<int> CountActiveAsync(int assetId, CancellationToken ct = default);

    /// <summary>Total size of every document uploaded by the user, including Revoked ones (their blobs are kept). 0 when none.</summary>
    Task<long> SumSizeByUploaderAsync(int uploaderId, CancellationToken ct = default);

    /// <summary>Untracked document including its storage key (for download), or null.</summary>
    Task<AssetDocument?> GetOwnedAsync(int vaultId, int assetId, int documentId, int ownerId, CancellationToken ct = default);

    /// <summary>Tracked document, or null.</summary>
    Task<AssetDocument?> GetOwnedForUpdateAsync(int vaultId, int assetId, int documentId, int ownerId, CancellationToken ct = default);

    Task<List<AssetDocument>> GetActiveByAssetForUpdateAsync(int assetId, CancellationToken ct = default);

    Task<List<AssetDocument>> GetActiveByVaultForUpdateAsync(int vaultId, CancellationToken ct = default);

    void Add(AssetDocument document);
}
