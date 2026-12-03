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
