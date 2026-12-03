using System.Security.Cryptography;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using DigitalVault.DAL.FileStore;

namespace DigitalVault.BLL.Services.Vaults;

/// <summary>
/// Documents of an asset. Every query is scoped by vault, asset and owner (404 otherwise). The file is encrypted with the asset's
/// data key before it is stored (see <see cref="AssetSecretProtector"/>); metadata and blob are written in one transaction.
/// </summary>
public sealed class DocumentService : IDocumentService
{
    private readonly IVaultRepository _vaults;
    private readonly IAssetRepository _assets;
    private readonly IDocumentRepository _documents;
    private readonly IFileStorage _files;
    private readonly VaultChangeGuard _guard;
    private readonly AssetSecretProtector _protector;
    private readonly AssetKeyProvider _keys;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public DocumentService(
        IVaultRepository vaults,
        IAssetRepository assets,
        IDocumentRepository documents,
        IFileStorage files,
        VaultChangeGuard guard,
        AssetSecretProtector protector,
        AssetKeyProvider keys,
        IAuditService audit,
        ITransactionManager tx,
        ICurrentUser currentUser,
        IClock clock)
    {
        _vaults = vaults;
        _assets = assets;
        _documents = documents;
        _files = files;
        _guard = guard;
        _protector = protector;
        _keys = keys;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<DocumentDto> UploadAsync(int vaultId, int assetId, UploadDocumentRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var type = DocumentRules.ParseType(request.DocumentType);
        if (type is null)
        {
            throw new ValidationException("One or more validation errors occurred.", new Dictionary<string, string[]>
            {
                ["documentType"] = [DocumentRules.DocumentTypeError(request.DocumentType)!],
            });
        }

        var content = await ReadBoundedAsync(request.Content, ct);
        if (content.Length == 0)
        {
            throw new ValidationException("One or more validation errors occurred.", new Dictionary<string, string[]>
            {
                ["file"] = ["The file is empty."],
            });
        }

        var fileName = DocumentRules.SanitizeFileName(request.FileName);
        var contentType = DocumentRules.DetectContentType(fileName, content);
        var sha256 = DocumentRules.Sha256Hex(content);

        return await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            var asset = await _assets.GetOwnedForUpdateAsync(vaultId, assetId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);

            if (await _documents.CountActiveAsync(asset.AssetId, token) >= DocumentRules.MaxActivePerAsset)
            {
                throw new BusinessRuleException(
                    $"An asset can have at most {DocumentRules.MaxActivePerAsset} documents. Delete one first.", "DOCUMENT_LIMIT_REACHED");
            }

            var used = await _documents.SumSizeByUploaderAsync(ownerId, token); // includes Revoked: their blobs are kept
            if (used + content.Length > DocumentRules.MaxTotalBytesPerOwner)
            {
                throw new BusinessRuleException(
                    $"Your total document storage is limited to {DocumentRules.MaxTotalBytesPerOwner / (1024 * 1024)} MB. This file would exceed the limit.",
                    "STORAGE_QUOTA_EXCEEDED");
            }

            var storageKey = RandomNumberGenerator.GetHexString(32, lowercase: true);
            var key = await _keys.GetOrCreateAsync(asset.AssetId, ownerId, token);
            var encrypted = _protector.EncryptDocument(key.Key, asset.AssetId, key.Version, storageKey, content);
            CryptographicOperations.ZeroMemory(key.Key);

            _files.Add(storageKey, encrypted);
            var document = new AssetDocument
            {
                AssetId = asset.AssetId,
                FileName = fileName,
                DocumentType = type.Value,
                FileType = contentType,
                StoragePath = storageKey,
                IsEncrypted = true,
                Sha256 = sha256,
                SizeBytes = content.Length,
                UploadedBy = ownerId,
                Status = AssetDocumentStatus.Active,
                UploadedAt = _clock.UtcNow,
            };
            _documents.Add(document);
            await _tx.SaveChangesAsync(token); // the document id is part of the audit entry

            _audit.Record(AuditActions.DocumentUploaded, ownerId, true, document.DocumentId, "AssetDocument");
            return ToDto(document);
        }, ct: ct);
    }

    public async Task<IReadOnlyList<DocumentDto>> ListAsync(int vaultId, int assetId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        _ = await _assets.GetOwnedAsync(vaultId, assetId, ownerId, ct) ?? throw new NotFoundException();
        var rows = await _documents.ListActiveAsync(vaultId, assetId, ownerId, ct);
        return rows.Select(r => new DocumentDto(r.DocumentId, r.AssetId, r.FileName, r.DocumentType.ToString(), r.FileType,
            r.SizeBytes, r.Sha256, r.UploadedAt)).ToList();
    }

    public async Task<DocumentContentDto> DownloadAsync(int vaultId, int assetId, int documentId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();

        // The audit entry is written in the same transaction; the bytes leave this method only after the commit succeeded.
        return await _tx.ExecuteAsync(async token =>
        {
            var document = await _documents.GetOwnedAsync(vaultId, assetId, documentId, ownerId, token) ?? throw new NotFoundException();
            var blob = await _files.GetAsync(document.StoragePath, token) ?? throw new DataStoreException();
            var key = await _keys.FindAsync(document.AssetId, ownerId, token) ?? throw new DataStoreException();

            byte[] plaintext;
            try
            {
                plaintext = _protector.DecryptDocument(key.Key, document.AssetId, key.Version, document.StoragePath, blob);
            }
            catch (CryptographicException ex)
            {
                throw new DataStoreException(ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key.Key);
            }

            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(plaintext), Convert.FromHexString(document.Sha256)))
            {
                throw new DataStoreException();
            }

            _audit.Record(AuditActions.DocumentDownloaded, ownerId, true, document.DocumentId, "AssetDocument");
            return new DocumentContentDto(document.FileName, document.FileType, plaintext);
        }, ct: ct);
    }

    public async Task DeleteAsync(int vaultId, int assetId, int documentId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            var document = await _documents.GetOwnedForUpdateAsync(vaultId, assetId, documentId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);

            document.Status = AssetDocumentStatus.Revoked; // soft delete: the encrypted blob stays in STORED_FILES
            _audit.Record(AuditActions.DocumentDeleted, ownerId, true, document.DocumentId, "AssetDocument");
        }, ct: ct);
    }

    /// <summary>Reads at most the size limit; a longer stream is rejected without buffering the rest.</summary>
    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[DocumentRules.MaxFileBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), ct);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        if (total > DocumentRules.MaxFileBytes)
        {
            throw new PayloadTooLargeException($"The file must be at most {DocumentRules.MaxFileBytes / (1024 * 1024)} MB.");
        }

        return buffer.AsSpan(0, total).ToArray();
    }

    private static DocumentDto ToDto(AssetDocument d)
        => new(d.DocumentId, d.AssetId, d.FileName, d.DocumentType.ToString(), d.FileType, d.SizeBytes, d.Sha256, d.UploadedAt);
}
