using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class AuditLogRepository : IAuditLogRepository
{
    private readonly AppDbContext _context;

    public AuditLogRepository(AppDbContext context)
    {
        _context = context;
    }

    public void Add(AuditLog entry) => _context.AuditLogs.Add(entry);

    public async Task<PagedRows<ActivityRow>> GetUserPageAsync(int userId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.AuditLogs.AsNoTracking().Where(l => l.UserId == userId);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(l => l.Timestamp).ThenByDescending(l => l.LogId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(l => new ActivityRow(l.LogId, l.Timestamp, l.Action, l.EntityType, l.EntityId, l.Result, l.Ipaddress))
            .ToListAsync(ct);

        var names = await AuditEntityNameResolver.ResolveAsync(
            _context, items.Select(i => (i.EntityType, i.EntityId)), scopeUserId: userId, ct);
        var named = items
            .Select(i => i.EntityType is not null && i.EntityId.HasValue
                && names.TryGetValue((i.EntityType, i.EntityId.Value), out var name)
                ? i with { EntityName = name }
                : i)
            .ToList();
        return new PagedRows<ActivityRow>(named, total);
    }

    public async Task<PagedRows<VaultAccessRow>> GetVaultAccessPageAsync(
        int vaultId, int ownerId, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct = default)
    {
        // AUDIT_LOGS has no VaultId: match each entity type only against ids of that same type (entity types as written by the vault services).
        var query = _context.AuditLogs.AsNoTracking().Where(l =>
            (l.EntityType == "Vault" && l.EntityId == vaultId)
            || (l.EntityType == "Asset"
                && _context.DigitalAssets.Any(a => a.VaultId == vaultId && a.AssetId == l.EntityId))
            || (l.EntityType == "AssetDocument"
                && _context.AssetDocuments.Any(d => d.Asset.VaultId == vaultId && d.DocumentId == l.EntityId))
            || (l.EntityType == "BeneficiaryAssignment"
                && _context.BeneficiaryAssignments.Any(b => b.Asset.VaultId == vaultId && b.AssignmentId == l.EntityId)));

        if (fromUtc is not null)
        {
            var from = fromUtc.Value;
            query = query.Where(l => l.Timestamp >= from);
        }

        if (toUtc is not null)
        {
            var to = toUtc.Value;
            query = query.Where(l => l.Timestamp <= to);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(l => l.Timestamp).ThenByDescending(l => l.LogId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(l => new VaultAccessRow(l.LogId, l.Timestamp, l.Action, l.EntityType, l.EntityId, l.Result,
                l.UserId, l.User != null ? l.User.FullName : null))
            .ToListAsync(ct);

        var names = await AuditEntityNameResolver.ResolveAsync(
            _context, items.Select(i => (i.EntityType, i.EntityId)), scopeUserId: ownerId, ct);
        var named = items
            .Select(i => i.EntityType is not null && i.EntityId.HasValue
                && names.TryGetValue((i.EntityType, i.EntityId.Value), out var name)
                ? i with { EntityName = name }
                : i)
            .ToList();
        return new PagedRows<VaultAccessRow>(named, total);
    }
}
