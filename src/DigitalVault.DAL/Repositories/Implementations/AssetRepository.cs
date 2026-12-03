using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class AssetRepository : IAssetRepository
{
    private const string ActiveKeyStatus = "Active";

    private readonly AppDbContext _context;

    public AssetRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedRows<AssetListItem>> GetPageAsync(int vaultId, int ownerId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.DigitalAssets.AsNoTracking()
            .Where(a => a.VaultId == vaultId && a.Vault.OwnerId == ownerId && a.Status == AssetStatus.Active);
        var total = await query.CountAsync(ct);
        var items = await Project(query
                .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.AssetId)
                .Skip((page - 1) * pageSize).Take(pageSize))
            .ToListAsync(ct);
        return new PagedRows<AssetListItem>(items, total);
    }

    public Task<AssetListItem?> GetOwnedAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default)
        => Project(_context.DigitalAssets.AsNoTracking().Where(a =>
                a.AssetId == assetId && a.VaultId == vaultId && a.Vault.OwnerId == ownerId && a.Status == AssetStatus.Active))
            .FirstOrDefaultAsync(ct);

    public Task<byte[]?> GetHandoverInstructionsAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default)
        => _context.DigitalAssets.AsNoTracking()
            .Where(a => a.AssetId == assetId && a.VaultId == vaultId && a.Vault.OwnerId == ownerId && a.Status == AssetStatus.Active)
            .Select(a => a.HandoverInstructionsEncrypted)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<AllocationRow>> GetActiveAllocationsAsync(int assetId, CancellationToken ct = default)
        => await _context.BeneficiaryAssignments.AsNoTracking()
            .Where(b => b.AssetId == assetId && b.Status == BeneficiaryAssignmentStatus.Active)
            .OrderBy(b => b.AssignmentId)
            .Select(b => new AllocationRow(b.AssignmentId, b.BeneficiaryId, b.Beneficiary.FullName, b.Beneficiary.Email, b.Allocation, b.ConcurrencyStamp))
            .ToListAsync(ct);

    public Task<DigitalAsset?> GetOwnedForUpdateAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default)
        => _context.DigitalAssets.FirstOrDefaultAsync(a =>
            a.AssetId == assetId && a.VaultId == vaultId && a.Vault.OwnerId == ownerId && a.Status == AssetStatus.Active, ct);

    public Task<List<DigitalAsset>> GetActiveInVaultForUpdateAsync(int vaultId, CancellationToken ct = default)
        => _context.DigitalAssets
            .Include(a => a.BeneficiaryAssignments.Where(b => b.Status == BeneficiaryAssignmentStatus.Active))
            .Where(a => a.VaultId == vaultId && a.Status == AssetStatus.Active)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AssetNameRow>> GetActiveNamesAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => await _context.DigitalAssets.AsNoTracking()
            .Where(a => a.VaultId == vaultId && a.Vault.OwnerId == ownerId && a.Status == AssetStatus.Active)
            .OrderBy(a => a.AssetId)
            .Select(a => new AssetNameRow(a.AssetId, a.AssetName, a.AssetType))
            .ToListAsync(ct);

    public Task<EncryptionKey?> GetActiveKeyAsync(int assetId, CancellationToken ct = default)
        => _context.EncryptionKeys
            .Where(k => k.AssetId == assetId && k.Status == ActiveKeyStatus)
            .OrderByDescending(k => k.KeyVersion)
            .FirstOrDefaultAsync(ct);

    public void Add(DigitalAsset asset) => _context.DigitalAssets.Add(asset);

    public void AddKey(EncryptionKey key) => _context.EncryptionKeys.Add(key);

    public void Touch(DigitalAsset asset) => _context.TouchConcurrency(asset);

    private static IQueryable<AssetListItem> Project(IQueryable<DigitalAsset> query)
        => query.Select(a => new AssetListItem(
            a.AssetId, a.VaultId, a.AssetName, a.AssetType, a.Description,
            a.EncryptedPayload != null,
            a.BeneficiaryAssignments.Where(b => b.Status == BeneficiaryAssignmentStatus.Active).Sum(b => b.Allocation),
            a.CreatedAt, a.UpdatedAt, a.ConcurrencyStamp));
}
