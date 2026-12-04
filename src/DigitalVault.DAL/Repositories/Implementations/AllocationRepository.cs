using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class AllocationRepository : IAllocationRepository
{
    private readonly AppDbContext _context;

    public AllocationRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<VaultAllocationRow>> GetActiveInVaultAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => await _context.BeneficiaryAssignments.AsNoTracking()
            .Where(b => b.Status == BeneficiaryAssignmentStatus.Active
                && b.Asset.Status == AssetStatus.Active && b.Asset.VaultId == vaultId && b.Asset.Vault.OwnerId == ownerId)
            .OrderBy(b => b.AssetId).ThenBy(b => b.AssignmentId)
            .Select(b => new VaultAllocationRow(b.AssetId, b.AssignmentId, b.BeneficiaryId, b.Beneficiary.FullName, b.Beneficiary.Email,
                b.Allocation, b.ConcurrencyStamp))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<VaultBeneficiaryRow>> GetBeneficiariesInVaultAsync(int vaultId, int ownerId, CancellationToken ct = default)
    {
        var rows = await _context.BeneficiaryAssignments.AsNoTracking()
            .Where(b => b.Status == BeneficiaryAssignmentStatus.Active
                && b.Asset.Status == AssetStatus.Active && b.Asset.VaultId == vaultId && b.Asset.Vault.OwnerId == ownerId)
            .Select(b => new { b.BeneficiaryId, b.Beneficiary.FullName, b.Beneficiary.Email, b.Allocation })
            .ToListAsync(ct);
        return rows
            .GroupBy(r => r.BeneficiaryId)
            .Select(g => new VaultBeneficiaryRow(g.Key, g.First().FullName, g.First().Email, g.Count(), g.Sum(x => x.Allocation)))
            .OrderBy(r => r.FullName, StringComparer.Ordinal).ThenBy(r => r.BeneficiaryId)
            .ToList();
    }

    public Task<List<BeneficiaryAssignment>> GetActiveForBeneficiaryForUpdateAsync(int vaultId, int beneficiaryId, int ownerId, CancellationToken ct = default)
        => _context.BeneficiaryAssignments
            .Include(b => b.Asset)
            .Where(b => b.BeneficiaryId == beneficiaryId && b.Status == BeneficiaryAssignmentStatus.Active
                && b.Asset.Status == AssetStatus.Active && b.Asset.VaultId == vaultId && b.Asset.Vault.OwnerId == ownerId)
            .OrderBy(b => b.AssignmentId)
            .ToListAsync(ct);

    public Task<BeneficiaryAssignment?> GetOwnedForUpdateAsync(int vaultId, int allocationId, int ownerId, CancellationToken ct = default)
        => _context.BeneficiaryAssignments
            .Include(b => b.Asset)
            .Include(b => b.Beneficiary)
            .Where(b => b.AssignmentId == allocationId && b.Status == BeneficiaryAssignmentStatus.Active
                && b.Asset.Status == AssetStatus.Active && b.Asset.VaultId == vaultId && b.Asset.Vault.OwnerId == ownerId)
            .FirstOrDefaultAsync(ct);

    public Task<List<BeneficiaryAssignment>> GetActiveByAssetForUpdateAsync(int assetId, CancellationToken ct = default)
        => _context.BeneficiaryAssignments
            .Where(b => b.AssetId == assetId && b.Status == BeneficiaryAssignmentStatus.Active)
            .ToListAsync(ct);

    public void Add(BeneficiaryAssignment assignment) => _context.BeneficiaryAssignments.Add(assignment);
}
