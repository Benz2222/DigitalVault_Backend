namespace DigitalVault.BLL.DTOs.Admin;

public sealed record ProfessionalProfileDto(
    string ProfessionType,
    int MaxActiveCases,
    bool IsAcceptingCases,
    string? LicenseNumber,
    string? Organization,
    DateTime? VerifiedAt,
    int? VerifiedBy);

public sealed record AdminUserSummaryDto(
    int UserId,
    string FullName,
    string Email,
    string Status,
    IReadOnlyList<string> Roles,
    DateTime CreatedAt,
    bool IsAcceptingCases,
    int? MaxActiveCases);

public sealed record AdminUserDetailDto(
    int UserId,
    string FullName,
    string Email,
    string? Phone,
    string Status,
    IReadOnlyList<string> Roles,
    bool HasPassword,
    bool TwoFactorEnabled,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    ProfessionalProfileDto? ProfessionalProfile);

public sealed record CreateAdminUserProfileInput(
    int MaxActiveCases = 10,
    bool IsAcceptingCases = true,
    string? LicenseNumber = null,
    string? Organization = null);

public sealed record CreateAdminUserRequest(
    string FullName,
    string Email,
    string Role,
    CreateAdminUserProfileInput? Profile = null);

public sealed record UpdateAdminUserRequest(
    string FullName,
    string Email);

public sealed record UpdateUserRolesRequest(IReadOnlyList<string> Roles);

public sealed record LockUserRequest(string Reason);

public sealed record UpdateProfessionalProfileRequest(
    int MaxActiveCases,
    bool IsAcceptingCases,
    string? LicenseNumber,
    string? Organization);

public sealed record AdminReassignExecutorRequest(int? ExecutorUserId, string Reason);

public sealed record AdminReassignVerifierRequest(string Reason);

public sealed record AdminCancelCaseRequest(string Reason);

public sealed record SystemSettingDto(
    string Key,
    string Value,
    int? UpdatedBy,
    DateTime UpdatedAt);

public sealed record UpdateSystemSettingRequest(string Value);

public sealed record EncryptionPolicyDto(
    int ActiveKekVersion,
    int KeyRotationDays,
    bool EnforceAtRestEncryption);

public sealed record BackupPolicyDto(
    bool Enabled,
    string Schedule,
    int RetentionDays,
    string DestinationRegion,
    DateTime? LastRecordedBackupAt);

public sealed record DeadManSwitchPolicyDto(
    int DefaultFrequencyDays,
    int DefaultGracePeriodDays,
    int ReminderBeforeDays,
    int ExecutorAcceptSlaDays,
    int CoolingOffHours);

public sealed record AdminStatsDto(
    int TotalUsers,
    int ActiveUsers,
    int LockedUsers,
    int TotalVaults,
    int ActiveVaults,
    int UnderHandoverVaults,
    int ReleasedVaults,
    int ClosedVaults,
    int TotalHandoverCases,
    int OpenHandoverCases,
    int PendingLegalCases,
    int CompletedHandoverCases,
    int OpenSecurityAlerts);

public sealed record RbacRolePermissionDto(
    string Role,
    string Description,
    IReadOnlyList<string> Capabilities);

public sealed record SecurityAlertDto(
    long AlertId,
    string RuleCode,
    string Severity,
    string Status,
    int? UserId,
    string? UserEmail,
    int? VaultId,
    string Details,
    DateTime CreatedAt,
    int? ResolvedBy,
    string? ResolvedByName,
    DateTime? ResolvedAt,
    string? ResolutionNote);

public sealed record ResolveSecurityAlertRequest(string Note);

public sealed record IntegrationSettingDto(
    string Code,
    string DisplayName,
    string Provider,
    bool IsEnabled,
    DateTime? LastCheckedAt,
    string? LastCheckStatus);

public sealed record IntegrationCheckResultDto(
    string Code,
    string Provider,
    bool Healthy,
    string Status,
    string Message,
    DateTime CheckedAt);

public sealed record AdminAuditLogDto(
    long LogId,
    int? ActorUserId,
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
