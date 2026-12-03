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

    public async Task<PagedRows<VaultListItem>> GetPageAsync(
        int ownerId, IReadOnlyCollection<VaultStatus> statuses, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.DigitalVaults.AsNoTracking()
            .Where(v => v.OwnerId == ownerId && statuses.Contains(v.Status));
        var total = await query.CountAsync(ct);
        var items = await Project(query
                .OrderByDescending(v => v.CreatedAt).ThenByDescending(v => v.VaultId)
                .Skip((page - 1) * pageSize).Take(pageSize))
            .ToListAsync(ct);
        return new PagedRows<VaultListItem>(items, total);
    }

    public Task<VaultListItem?> GetOwnedAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => Project(_context.DigitalVaults.AsNoTracking().Where(v => v.VaultId == vaultId && v.OwnerId == ownerId))
            .FirstOrDefaultAsync(ct);

    public Task<byte[]?> GetHandoverInstructionsAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => _context.DigitalVaults.AsNoTracking()
            .Where(v => v.VaultId == vaultId && v.OwnerId == ownerId)
            .Select(v => v.HandoverInstructionsEncrypted)
            .FirstOrDefaultAsync(ct);

    public Task<Vault?> GetOwnedForUpdateAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => _context.DigitalVaults.FirstOrDefaultAsync(v => v.VaultId == vaultId && v.OwnerId == ownerId, ct);

    public Task<bool> HasOpenHandoverAsync(int vaultId, CancellationToken ct = default)
    {
        var open = StatusSets.OpenHandoverRequest;
        return _context.HandoverRequests.AsNoTracking().AnyAsync(r => r.VaultId == vaultId && open.Contains(r.Status), ct);
    }

    public Task<bool> IsOpenExecutorAsync(int vaultId, int userId, CancellationToken ct = default)
    {
        var open = StatusSets.OpenExecutorAssignment;
        return _context.ExecutorAssignments.AsNoTracking()
            .AnyAsync(e => e.VaultId == vaultId && e.ExecutorId == userId && open.Contains(e.Status), ct);
    }

    public void Add(Vault vault) => _context.DigitalVaults.Add(vault);

    public void Touch(Vault vault) => _context.TouchConcurrency(vault);

    private static IQueryable<VaultListItem> Project(IQueryable<Vault> query)
        => query.Select(v => new VaultListItem(
            v.VaultId, v.VaultName, v.Description, v.Status, v.CreatedAt, v.UpdatedAt, v.ConcurrencyStamp,
            v.DigitalAssets.Count(a => a.Status == AssetStatus.Active)));
}
