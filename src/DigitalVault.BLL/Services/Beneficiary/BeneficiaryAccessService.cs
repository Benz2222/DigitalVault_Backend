using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Beneficiary;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.FileStore;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Beneficiary;

/// <summary>
/// Inheritance access for the signed-in Beneficiary. The only door is a grant (HandoverCase In_Progress/Received) that belongs to the
/// caller; every query is scoped by grant AND caller, so someone else's grant or a missing grant is 404. Secrets and files are decrypted
/// with the same <see cref="AssetSecretProtector"/> the Owner side uses, and each view/download is audited in the same transaction.
/// </summary>
public sealed class BeneficiaryAccessService : IBeneficiaryAccessService
{
    private readonly IBeneficiaryAccessRepository _access;
    private readonly IBeneficiaryStepUpService _stepUp;
    private readonly IFileStorage _files;
    private readonly AssetSecretProtector _protector;
    private readonly AssetKeyProvider _keys;
    private readonly IEncryptionService _encryption;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public BeneficiaryAccessService(
        IBeneficiaryAccessRepository access,
        IBeneficiaryStepUpService stepUp,
        IFileStorage files,
        AssetSecretProtector protector,
        AssetKeyProvider keys,
        IEncryptionService encryption,
        IAuditService audit,
        ITransactionManager tx,
        ICurrentUser currentUser,
        IClock clock)
    {
        _access = access;
        _stepUp = stepUp;
        _files = files;
        _protector = protector;
        _keys = keys;
        _encryption = encryption;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<IReadOnlyList<DesignationDto>> GetDesignationsAsync(CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        var rows = await _access.GetDesignationsAsync(userId, ct);
        return rows.Select(r => new DesignationDto(r.VaultId, r.VaultName, r.OwnerName, r.Status.ToString())).ToList();
    }

    public async Task<PagedResult<InheritanceSummaryDto>> ListInheritancesAsync(int page, int pageSize, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        PagingRules.Validate(page, pageSize);
        await _stepUp.EnsureValidAsync(userId, ct);

        var rows = await _access.GetGrantsPageAsync(userId, page, pageSize, ct);
        var items = rows.Items
            .Select(r => new InheritanceSummaryDto(r.GrantId, r.AssetId, r.AssetName, r.AssetType, r.Allocation, r.VaultId, r.VaultName,
                r.RequestId, r.CaseNumber, r.Status.ToString(), r.GrantedAt, r.ReceivedAt))
            .ToList();
        return new PagedResult<InheritanceSummaryDto>(items, page, pageSize, rows.TotalCount);
    }

    public async Task<InheritanceDetailDto> GetInheritanceAsync(int grantId, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        await _stepUp.EnsureValidAsync(userId, ct);

        // The audit entry is written in the same transaction; the secret leaves this method only after the commit succeeded.
        return await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var grant = await _access.GetGrantAsync(grantId, userId, token) ?? throw new NotFoundException();
            var asset = grant.Assignment.Asset;
            var vault = asset.Vault;
            var ownerId = vault.OwnerId;

            var secret = new Dictionary<string, string>();
            string? assetInstructions = null;
            if (asset.EncryptedPayload is not null || asset.HandoverInstructionsEncrypted is not null)
            {
                var key = await _keys.FindAsync(asset.AssetId, ownerId, token) ?? throw new DataStoreException();
                try
                {
                    if (asset.EncryptedPayload is { } payload)
                    {
                        var json = _protector.Decrypt(key.Key, asset.AssetId, key.Version, payload);
                        secret = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
                        CryptographicOperations.ZeroMemory(json);
                    }

                    if (asset.HandoverInstructionsEncrypted is { } encrypted)
                    {
                        var plain = _protector.DecryptInstructions(key.Key, asset.AssetId, key.Version, encrypted);
                        assetInstructions = Encoding.UTF8.GetString(plain);
                        CryptographicOperations.ZeroMemory(plain);
                    }
                }
                catch (CryptographicException ex)
                {
                    throw new DataStoreException(ex);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key.Key);
                }
            }

            string? vaultInstructions = null;
            if (vault.HandoverInstructionsEncrypted is { } vaultEncrypted)
            {
                try
                {
                    var plain = _encryption.Decrypt(vaultEncrypted, ownerId, $"vault-instructions:{vault.VaultId}");
                    vaultInstructions = Encoding.UTF8.GetString(plain);
                    CryptographicOperations.ZeroMemory(plain);
                }
                catch (CryptographicException ex)
                {
                    throw new DataStoreException(ex);
                }
            }

            grant.FirstAccessedAt ??= _clock.UtcNow;
            _audit.Record(AuditActions.BeneficiaryAssetViewed, userId, true, asset.AssetId, "Asset");

            return new InheritanceDetailDto(grant.HandoverId, asset.AssetId, asset.AssetName, asset.AssetType, asset.Description,
                grant.Assignment.Allocation, vault.VaultId, vault.VaultName, grant.RequestId, grant.Request.CaseNumber,
                grant.Status.ToString(), grant.GrantedAt, grant.ReceivedAt, secret, assetInstructions, vaultInstructions);
        }, IsolationLevel.ReadCommitted, ct));
    }

    public async Task<IReadOnlyList<DocumentDto>> ListDocumentsAsync(int grantId, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        await _stepUp.EnsureValidAsync(userId, ct);

        if (!await _access.GrantExistsAsync(grantId, userId, ct))
        {
            throw new NotFoundException();
        }

        var rows = await _access.ListGrantDocumentsAsync(grantId, userId, ct);
        return rows.Select(r => new DocumentDto(r.DocumentId, r.AssetId, r.FileName, r.DocumentType.ToString(), r.FileType,
            r.SizeBytes, r.Sha256, r.UploadedAt)).ToList();
    }

    public async Task<DocumentContentDto> DownloadDocumentAsync(int grantId, int documentId, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        await _stepUp.EnsureValidAsync(userId, ct);

        return await _tx.ExecuteAsync(async token =>
        {
            var document = await _access.GetGrantDocumentAsync(grantId, userId, documentId, token) ?? throw new NotFoundException();
            var blob = await _files.GetAsync(document.StoragePath, token) ?? throw new DataStoreException();
            var key = await _keys.FindAsync(document.AssetId, document.OwnerId, token) ?? throw new DataStoreException();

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

            _audit.Record(AuditActions.BeneficiaryDocumentDownloaded, userId, true, document.DocumentId, "AssetDocument");
            return new DocumentContentDto(document.FileName, document.FileType, plaintext);
        }, ct: ct);
    }
}
