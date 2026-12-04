using DigitalVault.DAL.Context;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class OwnerOverviewRepository : IOwnerOverviewRepository
{
    private readonly AppDbContext _context;

    public OwnerOverviewRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<OwnerDashboardRow> GetDashboardAsync(int ownerId, CancellationToken ct = default)
    {
        var vaults = _context.DigitalVaults.AsNoTracking().Where(v => v.OwnerId == ownerId && v.Status != VaultStatus.Closed);
        var vaultCount = await vaults.CountAsync(ct);

        // Per asset: total of its Active allocations (0 when none). Grouped in memory: one row per Active asset.
        var totals = await _context.DigitalAssets.AsNoTracking()
            .Where(a => a.Status == AssetStatus.Active && a.Vault.OwnerId == ownerId && a.Vault.Status != VaultStatus.Closed)
            .Select(a => a.BeneficiaryAssignments.Where(b => b.Status == BeneficiaryAssignmentStatus.Active).Sum(b => b.Allocation))
            .ToListAsync(ct);

        var beneficiaries = await _context.BeneficiaryAssignments.AsNoTracking()
            .Where(b => b.Status == BeneficiaryAssignmentStatus.Active && b.Asset.Status == AssetStatus.Active
                && b.Asset.Vault.OwnerId == ownerId && b.Asset.Vault.Status != VaultStatus.Closed)
            .Select(b => b.BeneficiaryId).Distinct().CountAsync(ct);

        var openExecutor = StatusSets.OpenExecutorAssignment;
        var withExecutor = await vaults.CountAsync(v => v.ExecutorAssignments.Any(e => openExecutor.Contains(e.Status)), ct);

        var openHandover = StatusSets.OpenHandoverRequest;
        var openCases = await _context.HandoverRequests.AsNoTracking()
            .CountAsync(r => r.Vault.OwnerId == ownerId && r.Vault.Status != VaultStatus.Closed && openHandover.Contains(r.Status), ct);

        return new OwnerDashboardRow(
            vaultCount,
            totals.Count,
            totals.Count(t => t >= 100m),
            totals.Count(t => t > 0m && t < 100m),
            totals.Count(t => t <= 0m),
            beneficiaries,
            withExecutor,
            openCases);
    }

    public async Task<VaultReadinessRow> GetReadinessAsync(int vaultId, int ownerId, CancellationToken ct = default)
    {
        var assets = await _context.DigitalAssets.AsNoTracking()
            .Where(a => a.VaultId == vaultId && a.Vault.OwnerId == ownerId && a.Status == AssetStatus.Active)
            .OrderBy(a => a.AssetId)
            .Select(a => new ReadinessAssetRow(a.AssetId, a.AssetName,
                a.BeneficiaryAssignments.Where(b => b.Status == BeneficiaryAssignmentStatus.Active).Sum(b => b.Allocation)))
            .ToListAsync(ct);

        var inactive = await _context.BeneficiaryAssignments.AsNoTracking()
            .Where(b => b.Status == BeneficiaryAssignmentStatus.Active && b.Asset.Status == AssetStatus.Active
                && b.Asset.VaultId == vaultId && b.Asset.Vault.OwnerId == ownerId && b.Beneficiary.Status != UserStatus.Active)
            .Select(b => b.BeneficiaryId).Distinct().CountAsync(ct);

        var openExecutor = StatusSets.OpenExecutorAssignment;
        var hasExecutor = await _context.ExecutorAssignments.AsNoTracking()
            .AnyAsync(e => e.VaultId == vaultId && e.Vault.OwnerId == ownerId && openExecutor.Contains(e.Status), ct);

        return new VaultReadinessRow(assets, inactive, hasExecutor);
    }
}
