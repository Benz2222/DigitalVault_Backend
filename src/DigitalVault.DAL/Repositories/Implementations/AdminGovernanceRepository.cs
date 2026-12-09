using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class AdminGovernanceRepository : IAdminGovernanceRepository
{
    private readonly AppDbContext _context;

    public AdminGovernanceRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<SystemSetting>> ListSettingsAsync(CancellationToken ct = default)
        => await _context.SystemSettings.AsNoTracking()
            .OrderBy(s => s.Key)
            .ToListAsync(ct);

    public Task<SystemSetting?> GetSettingAsync(string key, CancellationToken ct = default)
        => _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == key, ct);

    public void AddSetting(SystemSetting setting) => _context.SystemSettings.Add(setting);

    public async Task<PagedRows<SecurityAlert>> ListAlertsAsync(
        SecurityAlertSeverity? severity, SecurityAlertStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.SecurityAlerts.AsNoTracking()
            .Include(a => a.User)
            .Include(a => a.Vault)
            .Include(a => a.ResolvedByNavigation)
            .AsQueryable();

        if (severity.HasValue)
        {
            query = query.Where(a => a.Severity == severity.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(a => a.Status == status.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.AlertId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedRows<SecurityAlert>(items, total);
    }

    public Task<SecurityAlert?> GetAlertByIdAsync(long alertId, CancellationToken ct = default)
        => _context.SecurityAlerts
            .Include(a => a.User)
            .Include(a => a.Vault)
            .Include(a => a.ResolvedByNavigation)
            .FirstOrDefaultAsync(a => a.AlertId == alertId, ct);

    public async Task LoadAlertResolverAsync(SecurityAlert alert, CancellationToken ct = default)
    {
        if (alert.ResolvedBy.HasValue && alert.ResolvedByNavigation is null)
        {
            await _context.Entry(alert).Reference(a => a.ResolvedByNavigation).LoadAsync(ct);
        }
    }

    public Task<bool> HasOpenAlertAsync(string ruleCode, int? userId, int? vaultId, CancellationToken ct = default)
        => _context.SecurityAlerts.AsNoTracking()
            .AnyAsync(a => a.RuleCode == ruleCode
                && a.Status == SecurityAlertStatus.Open
                && a.UserId == userId
                && a.VaultId == vaultId, ct);

    public void AddAlert(SecurityAlert alert) => _context.SecurityAlerts.Add(alert);

    public async Task<IReadOnlyList<AuditSpikeCandidate>> GetAuditSpikesByUserAsync(
        IReadOnlyCollection<string> actions,
        string? requiredResult,
        DateTime sinceUtc,
        int minCount,
        CancellationToken ct = default)
    {
        var query = _context.AuditLogs.AsNoTracking()
            .Where(a => a.UserId != null
                && a.Timestamp >= sinceUtc
                && actions.Contains(a.Action));

        if (!string.IsNullOrWhiteSpace(requiredResult))
        {
            query = query.Where(a => a.Result == requiredResult);
        }

        return await query
            .GroupBy(a => a.UserId!.Value)
            .Where(g => g.Count() >= minCount)
            .Select(g => new AuditSpikeCandidate(g.Key, null, g.Count()))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<IntegrationSetting>> ListIntegrationsAsync(CancellationToken ct = default)
        => await _context.IntegrationSettings.AsNoTracking()
            .OrderBy(i => i.Code)
            .ToListAsync(ct);

    public Task<IntegrationSetting?> GetIntegrationAsync(string code, CancellationToken ct = default)
        => _context.IntegrationSettings.FirstOrDefaultAsync(i => i.Code == code, ct);

    public void AddIntegration(IntegrationSetting integration) => _context.IntegrationSettings.Add(integration);

    public async Task<PagedRows<AdminAuditLogRow>> ListAuditLogsAsync(
        int? actorUserId,
        string? action,
        string? entityType,
        int? entityId,
        string? outcome,
        DateTime? fromUtc,
        DateTime? toUtc,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var query = _context.AuditLogs.AsNoTracking().AsQueryable();

        if (actorUserId.HasValue)
        {
            query = query.Where(a => a.UserId == actorUserId.Value);
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            var act = action.Trim();
            query = query.Where(a => a.Action == act);
        }

        if (!string.IsNullOrWhiteSpace(entityType))
        {
            var et = entityType.Trim();
            query = query.Where(a => a.EntityType == et);
        }

        if (entityId.HasValue)
        {
            query = query.Where(a => a.EntityId == entityId.Value);
        }

        if (!string.IsNullOrWhiteSpace(outcome))
        {
            var res = outcome.Trim();
            query = query.Where(a => a.Result == res);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(a => a.Timestamp >= fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(a => a.Timestamp <= toUtc.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(a => a.Timestamp)
            .ThenByDescending(a => a.LogId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(a => new AdminAuditLogRow(
                a.LogId,
                a.UserId,
                a.User != null ? a.User.FullName : null,
                a.User != null ? a.User.Email : null,
                a.Timestamp,
                a.Action,
                a.EntityType,
                a.EntityId,
                a.Result,
                a.Ipaddress,
                null,
                a.Details))
            .ToListAsync(ct);

        var enriched = await EnrichEntityNamesAsync(items, ct);
        return new PagedRows<AdminAuditLogRow>(enriched, total);
    }

    public async Task<AdminAuditLogRow?> GetAuditLogByIdAsync(long logId, CancellationToken ct = default)
    {
        var row = await _context.AuditLogs.AsNoTracking()
            .Where(a => a.LogId == logId)
            .Select(a => new AdminAuditLogRow(
                a.LogId,
                a.UserId,
                a.User != null ? a.User.FullName : null,
                a.User != null ? a.User.Email : null,
                a.Timestamp,
                a.Action,
                a.EntityType,
                a.EntityId,
                a.Result,
                a.Ipaddress,
                null,
                a.Details))
            .FirstOrDefaultAsync(ct);

        if (row is null)
        {
            return null;
        }

        var enriched = await EnrichEntityNamesAsync([row], ct);
        return enriched[0];
    }

    private async Task<IReadOnlyList<AdminAuditLogRow>> EnrichEntityNamesAsync(
        IReadOnlyList<AdminAuditLogRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return rows;
        }

        var names = await AuditEntityNameResolver.ResolveAsync(
            _context, rows.Select(r => (r.EntityType, r.EntityId)), scopeUserId: null, ct);

        return rows
            .Select(r =>
            {
                if (r.EntityId.HasValue
                    && r.EntityType is not null
                    && names.TryGetValue((r.EntityType, r.EntityId.Value), out var entityName))
                {
                    return r with { EntityName = entityName };
                }

                // Integration checks have no entity id; name the provider from the action.
                return r.EntityType == "Integration" && r.EntityId is null
                    && r.Action.StartsWith("Admin.VnPay", StringComparison.Ordinal)
                    ? r with { EntityName = "VNPay" }
                    : r;
            })
            .ToList();
    }
}
