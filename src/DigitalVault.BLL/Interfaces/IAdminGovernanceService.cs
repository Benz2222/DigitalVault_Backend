using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.Interfaces;

public interface IAdminGovernanceService
{
    Task<AdminStatsDto> GetStatsAsync(CancellationToken ct = default);

    IReadOnlyList<RbacRolePermissionDto> GetRbacMatrix();

    Task<IReadOnlyList<SystemSettingDto>> ListSettingsAsync(CancellationToken ct = default);

    Task<SystemSettingDto> UpsertSettingAsync(string key, UpdateSystemSettingRequest request, CancellationToken ct = default);

    Task<EncryptionPolicyDto> GetEncryptionPolicyAsync(CancellationToken ct = default);

    Task<EncryptionPolicyDto> UpdateEncryptionPolicyAsync(EncryptionPolicyDto request, CancellationToken ct = default);

    Task<BackupPolicyDto> GetBackupPolicyAsync(CancellationToken ct = default);

    Task<BackupPolicyDto> UpdateBackupPolicyAsync(BackupPolicyDto request, CancellationToken ct = default);

    Task<DeadManSwitchPolicyDto> GetDeadManSwitchPolicyAsync(CancellationToken ct = default);

    Task<DeadManSwitchPolicyDto> UpdateDeadManSwitchPolicyAsync(DeadManSwitchPolicyDto request, CancellationToken ct = default);

    Task<PagedResult<SecurityAlertDto>> ListSecurityAlertsAsync(
        string? severity, string? status, int page, int pageSize, CancellationToken ct = default);

    Task<SecurityAlertDto> ResolveSecurityAlertAsync(
        long alertId, ResolveSecurityAlertRequest request, CancellationToken ct = default);

    Task<int> RunSecurityAlertScanAsync(CancellationToken ct = default);

    Task<IReadOnlyList<IntegrationSettingDto>> ListIntegrationsAsync(CancellationToken ct = default);

    Task<IntegrationCheckResultDto> CheckIntegrationAsync(string code, CancellationToken ct = default);
}
