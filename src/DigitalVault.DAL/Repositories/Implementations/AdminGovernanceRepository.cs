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
                a.Ipaddress))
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
                a.Ipaddress))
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

        var groups = rows
            .Where(r => r.EntityId.HasValue && !string.IsNullOrWhiteSpace(r.EntityType))
            .GroupBy(r => r.EntityType!, StringComparer.Ordinal)
            .ToList();

        if (groups.Count == 0)
        {
            return rows;
        }

        var names = new Dictionary<(string Type, int Id), string>();
        foreach (var group in groups)
        {
            var ids = group.Select(r => r.EntityId!.Value).Distinct().ToArray();
            var resolved = await LookupEntityNamesAsync(group.Key, ids, ct);
            foreach (var (id, name) in resolved)
            {
                names[(group.Key, id)] = name;
            }
        }

        if (names.Count == 0)
        {
            return rows;
        }

        return rows
            .Select(r => r.EntityId.HasValue
                && r.EntityType is not null
                && names.TryGetValue((r.EntityType, r.EntityId.Value), out var entityName)
                ? r with { EntityName = entityName }
                : r)
            .ToList();
    }

    private async Task<IReadOnlyList<(int Id, string Name)>> LookupEntityNamesAsync(
        string entityType, int[] ids, CancellationToken ct)
    {
        switch (entityType)
        {
            case "User":
                return (await _context.Users.AsNoTracking()
                    .Where(u => ids.Contains(u.UserId))
                    .Select(u => new { u.UserId, u.FullName, u.Email })
                    .ToListAsync(ct))
                    .Select(u => (u.UserId, string.IsNullOrWhiteSpace(u.FullName) ? u.Email : u.FullName))
                    .ToList();

            case "Vault":
                return (await _context.DigitalVaults.AsNoTracking()
                    .Where(v => ids.Contains(v.VaultId))
                    .Select(v => new { v.VaultId, v.VaultName })
                    .ToListAsync(ct))
                    .Select(v => (v.VaultId, v.VaultName))
                    .ToList();

            case "Asset":
                return (await _context.DigitalAssets.AsNoTracking()
                    .Where(a => ids.Contains(a.AssetId))
                    .Select(a => new { a.AssetId, a.AssetName })
                    .ToListAsync(ct))
                    .Select(a => (a.AssetId, a.AssetName))
                    .ToList();

            case "AssetDocument":
                return (await _context.AssetDocuments.AsNoTracking()
                    .Where(d => ids.Contains(d.DocumentId))
                    .Select(d => new { d.DocumentId, d.FileName })
                    .ToListAsync(ct))
                    .Select(d => (d.DocumentId, d.FileName))
                    .ToList();

            case "BeneficiaryAssignment":
                return (await _context.BeneficiaryAssignments.AsNoTracking()
                    .Where(ba => ids.Contains(ba.AssignmentId))
                    .Select(ba => new { ba.AssignmentId, ba.Asset.AssetName, BeneficiaryName = ba.Beneficiary.FullName })
                    .ToListAsync(ct))
                    .Select(ba => (ba.AssignmentId, $"{ba.AssetName} -> {ba.BeneficiaryName}"))
                    .ToList();

            case "ExecutorAssignment":
                return (await _context.ExecutorAssignments.AsNoTracking()
                    .Where(ea => ids.Contains(ea.ExecutorAssignmentId))
                    .Select(ea => new { ea.ExecutorAssignmentId, ea.Vault.VaultName, ExecutorName = ea.Executor.FullName })
                    .ToListAsync(ct))
                    .Select(ea => (ea.ExecutorAssignmentId, $"{ea.VaultName} ({ea.ExecutorName})"))
                    .ToList();

            case "HandoverRequest":
                return (await _context.HandoverRequests.AsNoTracking()
                    .Where(hr => ids.Contains(hr.RequestId))
                    .Select(hr => new { hr.RequestId, hr.CaseNumber, hr.Vault.VaultName })
                    .ToListAsync(ct))
                    .Select(hr => (hr.RequestId, $"{hr.CaseNumber} ({hr.VaultName})"))
                    .ToList();

            case "HandoverDocument":
                return (await _context.HandoverDocuments.AsNoTracking()
                    .Where(hd => ids.Contains(hd.HandoverDocumentId))
                    .Select(hd => new { hd.HandoverDocumentId, hd.FileName })
                    .ToListAsync(ct))
                    .Select(hd => (hd.HandoverDocumentId, hd.FileName))
                    .ToList();

            case "LegalVerification":
                return (await _context.LegalVerifications.AsNoTracking()
                    .Where(lv => ids.Contains(lv.VerificationId))
                    .Select(lv => new { lv.VerificationId, lv.Request.CaseNumber, lv.Round })
                    .ToListAsync(ct))
                    .Select(lv => (lv.VerificationId, $"{lv.CaseNumber} (Round {lv.Round})"))
                    .ToList();

            case "HandoverCase":
                return (await _context.HandoverCases.AsNoTracking()
                    .Where(hc => ids.Contains(hc.HandoverId))
                    .Select(hc => new { hc.HandoverId, hc.Request.CaseNumber, BeneficiaryName = hc.Assignment.Beneficiary.FullName })
                    .ToListAsync(ct))
                    .Select(hc => (hc.HandoverId, $"{hc.CaseNumber} -> {hc.BeneficiaryName}"))
                    .ToList();

            case "DigitalSignature":
                return (await _context.DigitalSignatures.AsNoTracking()
                    .Where(ds => ids.Contains(ds.SignatureId))
                    .Select(ds => new { ds.SignatureId, ds.Verification.Request.CaseNumber, SignerName = ds.Signer.FullName })
                    .ToListAsync(ct))
                    .Select(ds => (ds.SignatureId, $"{ds.CaseNumber} ({ds.SignerName})"))
                    .ToList();

            case "ProofOfLife":
                return (await _context.ProofOfLives.AsNoTracking()
                    .Where(p => ids.Contains(p.CheckId))
                    .Select(p => new { p.CheckId, p.User.FullName, p.User.Email })
                    .ToListAsync(ct))
                    .Select(p => (p.CheckId, string.IsNullOrWhiteSpace(p.FullName) ? p.Email : p.FullName))
                    .ToList();

            default:
                return [];
        }
    }
}
