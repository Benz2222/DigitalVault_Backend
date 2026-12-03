using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Vaults;

/// <summary>
/// Assets of the signed-in Owner. Every query is scoped by vault and owner; a revoked asset is treated as not found (404).
/// The secret is encrypted with a per-asset data key (see <see cref="AssetSecretProtector"/>) and is never returned by list/detail.
/// </summary>
public sealed class AssetService : IAssetService
{
    private readonly IVaultRepository _vaults;
    private readonly IAssetRepository _assets;
    private readonly IAllocationRepository _allocations;
    private readonly IDocumentRepository _documents;
    private readonly VaultChangeGuard _guard;
    private readonly BeneficiaryAllocator _allocator;
    private readonly AssetSecretProtector _protector;
    private readonly AssetKeyProvider _keys;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;

    public AssetService(
        IVaultRepository vaults,
        IAssetRepository assets,
        IAllocationRepository allocations,
        IDocumentRepository documents,
        VaultChangeGuard guard,
        BeneficiaryAllocator allocator,
        AssetSecretProtector protector,
        AssetKeyProvider keys,
        IAuditService audit,
        ITransactionManager tx,
        ICurrentUser currentUser)
    {
        _vaults = vaults;
        _assets = assets;
        _allocations = allocations;
        _documents = documents;
        _guard = guard;
        _allocator = allocator;
        _protector = protector;
        _keys = keys;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
    }

    public async Task<PagedResult<AssetSummaryDto>> ListAsync(int vaultId, int page, int pageSize, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        PagingRules.Validate(page, pageSize);

        _ = await _vaults.GetOwnedAsync(vaultId, ownerId, ct) ?? throw new NotFoundException();
        var rows = await _assets.GetPageAsync(vaultId, ownerId, page, pageSize, ct);
        return new PagedResult<AssetSummaryDto>(
            rows.Items.Select(a => new AssetSummaryDto(a.AssetId, a.VaultId, a.AssetName, a.AssetType, a.Description,
                a.HasSecret, a.AllocatedPercentage, a.CreatedAt, a.UpdatedAt, a.ConcurrencyStamp)).ToList(),
            page, pageSize, rows.TotalCount);
    }

    public async Task<AssetDetailDto> CreateAsync(int vaultId, CreateAssetRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        errors.Add("name", AssetRules.NameError(request.Name));
        errors.Add("category", AssetRules.CategoryError(request.Category));
        errors.Add("description", AssetRules.DescriptionError(request.Description));
        errors.AddRange("secret", AssetRules.SecretErrors(request.Secret));
        var beneficiaries = request.Beneficiaries ?? [];
        if (beneficiaries.Count > AssetRules.MaxBeneficiariesPerRequest)
        {
            errors.Add("beneficiaries", $"At most {AssetRules.MaxBeneficiariesPerRequest} beneficiaries can be added at once.");
        }
        else
        {
            for (var i = 0; i < beneficiaries.Count; i++)
            {
                BeneficiaryAllocator.Validate(beneficiaries[i], $"beneficiaries[{i}].", errors);
            }

            var emails = beneficiaries.Where(b => b is not null).Select(b => EmailNormalizer.Normalize(b.Email)).ToList();
            if (emails.Distinct().Count() != emails.Count)
            {
                errors.Add("beneficiaries", "Each beneficiary email can appear only once.");
            }
        }

        errors.ThrowIfAny();

        var assetId = await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);

            // Serialises asset creation against closing/renaming the same vault (the second writer gets 409).
            _vaults.Touch(vault);

            var asset = new DigitalAsset
            {
                VaultId = vault.VaultId,
                AssetName = request.Name.Trim(),
                AssetType = AssetRules.NormalizeCategory(request.Category)!,
                Description = TextUtil.TruncateOrNull(request.Description?.Trim(), AssetRules.DescriptionMaxLength),
                Status = AssetStatus.Active,
            };
            _assets.Add(asset);
            await _tx.SaveChangesAsync(token); // the asset id is part of the encryption context

            // The data key is always created here (once per transaction) so that later uploads find it instead of racing to create it.
            var key = await _keys.GetOrCreateAsync(asset.AssetId, ownerId, token);
            try
            {
                if (request.Secret is { Count: > 0 })
                {
                    WriteSecret(asset, key, request.Secret);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key.Key);
            }

            if (beneficiaries.Count > 0)
            {
                var created = await _allocator.AddAsync(asset, ownerId, beneficiaries, token);
                await _tx.SaveChangesAsync(token); // assigns the allocation ids
                foreach (var (assignment, _) in created)
                {
                    _audit.Record(AuditActions.AllocationCreated, ownerId, true, assignment.AssignmentId, "BeneficiaryAssignment");
                }
            }

            _audit.Record(AuditActions.AssetCreated, ownerId, true, asset.AssetId, "Asset");
            return asset.AssetId;
        }, ct: ct);

        return await GetAsync(vaultId, assetId, ct);
    }

    public async Task<AssetDetailDto> GetAsync(int vaultId, int assetId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var row = await _assets.GetOwnedAsync(vaultId, assetId, ownerId, ct) ?? throw new NotFoundException();
        var allocations = await _assets.GetActiveAllocationsAsync(assetId, ct);
        var instructions = await ReadInstructionsAsync(vaultId, assetId, ownerId, ct);
        return new AssetDetailDto(row.AssetId, row.VaultId, row.AssetName, row.AssetType, row.Description, row.HasSecret,
            row.AllocatedPercentage, row.CreatedAt, row.UpdatedAt, row.ConcurrencyStamp,
            allocations.Select(a => new AllocationDto(a.AssignmentId, a.BeneficiaryId, a.FullName, a.Email, a.Allocation, a.ConcurrencyStamp)).ToList(),
            instructions);
    }

    public async Task<AssetDetailDto> UpdateHandoverInstructionsAsync(
        int vaultId, int assetId, UpdateHandoverInstructionsRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        errors.Add("instructions", HandoverInstructionRules.InstructionsError(request.Instructions));
        if (request.Version == Guid.Empty)
        {
            errors.Add("version", "Version is required.");
        }

        errors.ThrowIfAny();

        await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            var asset = await _assets.GetOwnedForUpdateAsync(vaultId, assetId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);
            if (asset.ConcurrencyStamp != request.Version)
            {
                throw new ConflictException("The asset was modified by someone else. Reload and try again.", ConcurrencyRetry.ConflictCode);
            }

            if (HandoverInstructionRules.IsEmpty(request.Instructions))
            {
                asset.HandoverInstructionsEncrypted = null;
            }
            else
            {
                var key = await _keys.GetOrCreateAsync(asset.AssetId, ownerId, token);
                var plaintext = Encoding.UTF8.GetBytes(request.Instructions!);
                asset.HandoverInstructionsEncrypted = _protector.EncryptInstructions(key.Key, asset.AssetId, key.Version, plaintext);
                CryptographicOperations.ZeroMemory(key.Key);
                CryptographicOperations.ZeroMemory(plaintext);
            }

            _audit.Record(AuditActions.AssetInstructionsUpdated, ownerId, true, asset.AssetId, "Asset");
        }, ct: ct);

        return await GetAsync(vaultId, assetId, ct);
    }

    private async Task<string?> ReadInstructionsAsync(int vaultId, int assetId, int ownerId, CancellationToken ct)
    {
        var encrypted = await _assets.GetHandoverInstructionsAsync(vaultId, assetId, ownerId, ct);
        if (encrypted is null)
        {
            return null;
        }

        var key = await _keys.FindAsync(assetId, ownerId, ct) ?? throw new DataStoreException();
        try
        {
            var plaintext = _protector.DecryptInstructions(key.Key, assetId, key.Version, encrypted);
            var text = Encoding.UTF8.GetString(plaintext);
            CryptographicOperations.ZeroMemory(plaintext);
            return text;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key.Key);
        }
    }

    public async Task<AssetDetailDto> UpdateAsync(int vaultId, int assetId, UpdateAssetRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        errors.Add("name", AssetRules.NameError(request.Name));
        errors.Add("category", AssetRules.CategoryError(request.Category));
        errors.Add("description", AssetRules.DescriptionError(request.Description));
        errors.AddRange("secret", AssetRules.SecretErrors(request.Secret));
        if (request.Version == Guid.Empty)
        {
            errors.Add("version", "Version is required.");
        }

        errors.ThrowIfAny();

        await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            var asset = await _assets.GetOwnedForUpdateAsync(vaultId, assetId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);
            if (asset.ConcurrencyStamp != request.Version)
            {
                throw new ConflictException("The asset was modified by someone else. Reload and try again.", ConcurrencyRetry.ConflictCode);
            }

            asset.AssetName = request.Name.Trim();
            asset.AssetType = AssetRules.NormalizeCategory(request.Category)!;
            asset.Description = TextUtil.TruncateOrNull(request.Description?.Trim(), AssetRules.DescriptionMaxLength);

            if (request.Secret is { Count: 0 })
            {
                asset.EncryptedPayload = null; // empty object clears the secret
            }
            else if (request.Secret is { } secret)
            {
                await WriteSecretAsync(asset, ownerId, secret, token);
            }

            _audit.Record(AuditActions.AssetUpdated, ownerId, true, asset.AssetId, "Asset");
        }, ct: ct);

        return await GetAsync(vaultId, assetId, ct);
    }

    public async Task DeleteAsync(int vaultId, int assetId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            var asset = await _assets.GetOwnedForUpdateAsync(vaultId, assetId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);

            foreach (var allocation in await _allocations.GetActiveByAssetForUpdateAsync(asset.AssetId, token))
            {
                allocation.Status = BeneficiaryAssignmentStatus.Revoked;
            }

            foreach (var document in await _documents.GetActiveByAssetForUpdateAsync(asset.AssetId, token))
            {
                document.Status = AssetDocumentStatus.Revoked; // the encrypted blob is kept
            }

            asset.Status = AssetStatus.Revoked;
            _audit.Record(AuditActions.AssetDeleted, ownerId, true, asset.AssetId, "Asset");
        }, ct: ct);
    }

    public async Task<AssetSecretDto> GetSecretAsync(int vaultId, int assetId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        return await _tx.ExecuteAsync(async token =>
        {
            var asset = await _assets.GetOwnedForUpdateAsync(vaultId, assetId, ownerId, token) ?? throw new NotFoundException();

            var secret = new Dictionary<string, string>();
            if (asset.EncryptedPayload is { } payload)
            {
                var key = await _keys.FindAsync(asset.AssetId, ownerId, token) ?? throw new DataStoreException();
                var json = _protector.Decrypt(key.Key, asset.AssetId, key.Version, payload);
                secret = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
                CryptographicOperations.ZeroMemory(key.Key);
                CryptographicOperations.ZeroMemory(json);
            }

            // Written in the same transaction; the secret leaves this method only after the commit succeeded.
            _audit.Record(AuditActions.AssetSecretViewed, ownerId, true, asset.AssetId, "Asset");
            return new AssetSecretDto(secret);
        }, ct: ct);
    }

    /// <summary>Encrypts <paramref name="secret"/> into the asset (creating the asset's data key on first use). The asset id must exist.</summary>
    private async Task WriteSecretAsync(DigitalAsset asset, int ownerId, Dictionary<string, string> secret, CancellationToken ct)
    {
        var key = await _keys.GetOrCreateAsync(asset.AssetId, ownerId, ct);
        try
        {
            WriteSecret(asset, key, secret);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key.Key);
        }
    }

    /// <summary>Encrypts with an already obtained key; the caller zeroes the key.</summary>
    private void WriteSecret(DigitalAsset asset, AssetDataKey key, Dictionary<string, string> secret)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(secret);
        asset.EncryptedPayload = _protector.Encrypt(key.Key, asset.AssetId, key.Version, json);
        CryptographicOperations.ZeroMemory(json);
    }
}
