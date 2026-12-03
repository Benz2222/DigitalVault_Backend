using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class VaultRepository : IVaultRepository
{
    private readonly AppDbContext _context;

    public VaultRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<Vault?> GetByIdAsync(int vaultId, CancellationToken ct = default)
        => _context.DigitalVaults.FirstOrDefaultAsync(v => v.VaultId == vaultId, ct);

    public Task<Vault?> GetByIdWithOwnerAsync(int vaultId, CancellationToken ct = default)
        => _context.DigitalVaults
            .Include(v => v.Owner)
            .FirstOrDefaultAsync(v => v.VaultId == vaultId, ct);

    public Task<Vault?> GetByIdWithAssetsAsync(int vaultId, CancellationToken ct = default)
        => _context.DigitalVaults
            .Include(v => v.DigitalAssets)
                .ThenInclude(a => a.BeneficiaryAssignments)
            .FirstOrDefaultAsync(v => v.VaultId == vaultId, ct);

    public Task<Vault?> GetOwnedAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => _context.DigitalVaults
            .Include(v => v.Owner)
            .FirstOrDefaultAsync(v => v.VaultId == vaultId && v.OwnerId == ownerId, ct);

    public Task<Vault?> GetOwnedWithAssetsAndBeneficiariesAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => _context.DigitalVaults
            .Include(v => v.Owner)
            .Include(v => v.DigitalAssets)
                .ThenInclude(a => a.BeneficiaryAssignments)
                    .ThenInclude(ba => ba.Beneficiary)
            .FirstOrDefaultAsync(v => v.VaultId == vaultId && v.OwnerId == ownerId, ct);

    public Task<Vault?> GetOwnedByNameAsync(int ownerId, string vaultName, CancellationToken ct = default)
        => _context.DigitalVaults.FirstOrDefaultAsync(v => v.OwnerId == ownerId && v.VaultName == vaultName, ct);

    public async Task<(IReadOnlyList<Vault> Items, int TotalCount)> ListByOwnerAsync(
        int ownerId, int page, int pageSize, CancellationToken ct = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize;

        var query = _context.DigitalVaults.AsNoTracking()
            .Where(v => v.OwnerId == ownerId);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(v => v.CreatedAt)
            .ThenByDescending(v => v.VaultId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<List<Vault>> GetActiveVaultsByOwnerAsync(int ownerId, CancellationToken ct = default)
        => _context.DigitalVaults
            .Include(v => v.Owner)
            .Where(v => v.OwnerId == ownerId && v.Status == VaultStatus.Active)
            .OrderBy(v => v.VaultId)
            .ToListAsync(ct);

    public Task<bool> HasActiveAssetsWithAllocationsAsync(int vaultId, CancellationToken ct = default)
        => _context.DigitalAssets.AsNoTracking()
            .AnyAsync(a => a.VaultId == vaultId
                && a.Status == AssetStatus.Active
                && a.BeneficiaryAssignments.Any(ba => ba.Status == BeneficiaryAssignmentStatus.Active), ct);

    public Task<List<BeneficiaryAssignment>> GetActiveAllocationsForVaultAsync(int vaultId, CancellationToken ct = default)
        => _context.BeneficiaryAssignments
            .Include(ba => ba.Asset)
            .Include(ba => ba.Beneficiary)
            .Where(ba => ba.Asset.VaultId == vaultId
                && ba.Asset.Status == AssetStatus.Active
                && ba.Status == BeneficiaryAssignmentStatus.Active)
            .OrderBy(ba => ba.AssignmentId)
            .ToListAsync(ct);

    public void Add(Vault vault) => _context.DigitalVaults.Add(vault);

    public void AddAsset(DigitalAsset asset) => _context.DigitalAssets.Add(asset);

    public void AddEncryptionKey(EncryptionKey key) => _context.EncryptionKeys.Add(key);

    public void AddBeneficiaryAssignment(BeneficiaryAssignment assignment) => _context.BeneficiaryAssignments.Add(assignment);

    public void TouchConcurrency(Vault vault) => _context.TouchConcurrency(vault);

    public void SetExpectedConcurrencyStamp(Vault vault, Guid expectedStamp)
        => _context.SetExpectedConcurrencyStamp(vault, expectedStamp);
}
