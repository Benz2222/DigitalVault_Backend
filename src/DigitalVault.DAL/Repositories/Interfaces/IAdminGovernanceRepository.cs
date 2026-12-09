using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

public sealed record AuditSpikeCandidate(int UserId, int? VaultId, int EventCount);

public sealed record AdminAuditLogRow(
    long LogId,
    int? UserId,
    string? ActorName,
    string? ActorEmail,
    DateTime Timestamp,
    string Action,
    string? EntityType,
    int? EntityId,
    string Result,
    string? IpAddress,
    string? EntityName = null,
    string? Details = null);

public interface IAdminGovernanceRepository
{
    Task<IReadOnlyList<SystemSetting>> ListSettingsAsync(CancellationToken ct = default);

    Task<SystemSetting?> GetSettingAsync(string key, CancellationToken ct = default);

    void AddSetting(SystemSetting setting);

    Task<PagedRows<SecurityAlert>> ListAlertsAsync(
        SecurityAlertSeverity? severity, SecurityAlertStatus? status, int page, int pageSize, CancellationToken ct = default);

    Task<SecurityAlert?> GetAlertByIdAsync(long alertId, CancellationToken ct = default);

    Task LoadAlertResolverAsync(SecurityAlert alert, CancellationToken ct = default);

    Task<bool> HasOpenAlertAsync(string ruleCode, int? userId, int? vaultId, CancellationToken ct = default);

    void AddAlert(SecurityAlert alert);

    Task<IReadOnlyList<AuditSpikeCandidate>> GetAuditSpikesByUserAsync(
        IReadOnlyCollection<string> actions,
        string? requiredResult,
        DateTime sinceUtc,
        int minCount,
        CancellationToken ct = default);

    Task<IReadOnlyList<IntegrationSetting>> ListIntegrationsAsync(CancellationToken ct = default);

    Task<IntegrationSetting?> GetIntegrationAsync(string code, CancellationToken ct = default);

    void AddIntegration(IntegrationSetting integration);

    Task<PagedRows<AdminAuditLogRow>> ListAuditLogsAsync(
        int? actorUserId,
        string? action,
        string? entityType,
        int? entityId,
        string? outcome,
        DateTime? fromUtc,
        DateTime? toUtc,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<AdminAuditLogRow?> GetAuditLogByIdAsync(long logId, CancellationToken ct = default);
}
