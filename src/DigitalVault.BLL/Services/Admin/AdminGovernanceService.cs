using System.Data;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Admin;

public sealed class AdminGovernanceService : IAdminGovernanceService
{
    public const string EncryptionPolicyKey = "encryption.policy";
    public const string BackupPolicyKey = "backup.policy";
    public const string DeadManSwitchPolicyKey = "deadManSwitch.defaults";

    private const string RuleBruteForceLogin = "BRUTE_FORCE_LOGIN";
    private const string RuleBulkDownload = "BULK_DOWNLOAD";
    private const string RuleRepeatedDenied = "REPEATED_ACCESS_DENIED";

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static readonly IReadOnlyDictionary<string, (string DisplayName, string Provider)> DefaultIntegrations =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["ekyc"] = ("eKYC Identity Verification", "DigitalVault.MockKycProvider"),
            ["digital-signature"] = ("Digital Signature Authority", "DigitalVault.MockSignatureProvider"),
            ["notary"] = ("Electronic Notary Gateway", "DigitalVault.MockNotaryGateway"),
            ["email"] = ("Email delivery (SMTP)", "SMTP (not configured)"),
        };

    private static readonly IReadOnlyList<RbacRolePermissionDto> StaticRbacMatrix =
    [
        new(
            RoleNames.Admin,
            "System administrator responsible for user governance, workflow intervention, audit review, security alerts, and policy configuration (no access to Owner secrets).",
            [
                "admin:users:read", "admin:users:create", "admin:users:update", "admin:users:delete", "admin:users:reset-password",
                "admin:users:roles", "admin:users:lock", "admin:users:professional-profile",
                "admin:cases:read", "admin:cases:reassign", "admin:cases:cancel",
                "admin:settings:read", "admin:settings:write", "admin:stats:read", "admin:rbac:read",
                "admin:security-alerts:read", "admin:security-alerts:resolve",
                "admin:integrations:read", "admin:integrations:check", "admin:audit-logs:read",
            ]),
        new(
            RoleNames.Owner,
            "Vault owner who manages encrypted digital assets, beneficiary allocations, executor nominations, proof-of-life check-ins, and false-trigger halts.",
            [
                "vaults:crud", "assets:crud", "assets:secret:read", "allocations:manage", "documents:manage",
                "executors:nominate", "proof-of-life:manage", "handover:halt", "handover:read-own", "vaults:access-log",
            ]),
        new(
            RoleNames.Executor,
            "Trusted executor who accepts vault stewardship, opens handover cases, uploads death certificate/evidence, chats with legal verifier, and releases approved grants.",
            [
                "assignments:accept", "assignments:decline",
                "handover:open", "handover:accept", "handover:decline", "handover:upload-documents",
                "handover:submit-legal", "handover:release", "handover:conversation", "handover:timeline",
            ]),
        new(
            RoleNames.LegalVerifier,
            "Independent notary/verifier who reviews submitted death certificates, chats with executor, verifies signatures, signs approvals (ECDSA P-256), or requests info/rejects.",
            [
                "legal:cases:read", "legal:documents:download", "legal:signature:verify",
                "legal:approve", "legal:reject", "legal:request-info", "legal:history:read",
                "handover:conversation", "handover:timeline",
            ]),
        new(
            RoleNames.Beneficiary,
            "Designated recipient who completes OTP step-up verification after release to view allocated asset secrets, download documents, and confirm final receipt.",
            [
                "beneficiary:step-up", "beneficiary:inheritances:read",
                "beneficiary:secret:decrypt", "beneficiary:documents:download", "beneficiary:receipt:confirm",
            ]),
    ];

    private readonly IAdminGovernanceRepository _gov;
    private readonly IAdminHandoverRepository _handoverStats;
    private readonly ISignatureService _signatureService;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly EncryptionOptions _encryptionOptions;
    private readonly ProofOfLifeOptions _polOptions;
    private readonly HandoverOptions _handoverOptions;
    private readonly IRuntimePolicyProvider? _policies;
    private readonly IEmailConnectivityChecker? _emailChecker;

    public AdminGovernanceService(
        IAdminGovernanceRepository gov,
        IAdminHandoverRepository handoverStats,
        ISignatureService signatureService,
        IAuditService audit,
        ITransactionManager tx,
        ICurrentUser currentUser,
        IClock clock,
        IOptions<EncryptionOptions> encryptionOptions,
        IOptions<ProofOfLifeOptions> polOptions,
        IOptions<HandoverOptions> handoverOptions,
        IRuntimePolicyProvider? policies = null,
        IEmailConnectivityChecker? emailChecker = null)
    {
        _emailChecker = emailChecker;
        _gov = gov;
        _handoverStats = handoverStats;
        _signatureService = signatureService;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
        _clock = clock;
        _encryptionOptions = encryptionOptions.Value;
        _polOptions = polOptions.Value;
        _handoverOptions = handoverOptions.Value;
        _policies = policies;
    }

    public async Task<AdminStatsDto> GetStatsAsync(CancellationToken ct = default)
    {
        var s = await _handoverStats.GetStatsAsync(ct);
        return new AdminStatsDto(
            s.TotalUsers,
            s.ActiveUsers,
            s.LockedUsers,
            s.TotalVaults,
            s.ActiveVaults,
            s.UnderHandoverVaults,
            s.ReleasedVaults,
            s.ClosedVaults,
            s.TotalHandoverCases,
            s.OpenHandoverCases,
            s.PendingLegalCases,
            s.CompletedHandoverCases,
            s.OpenSecurityAlerts);
    }

    public IReadOnlyList<RbacRolePermissionDto> GetRbacMatrix() => StaticRbacMatrix;

    public async Task<IReadOnlyList<SystemSettingDto>> ListSettingsAsync(CancellationToken ct = default)
    {
        var rows = await _gov.ListSettingsAsync(ct);
        return rows.Select(s => new SystemSettingDto(s.Key, s.Value, s.UpdatedBy, s.UpdatedAt)).ToList();
    }

    public async Task<SystemSettingDto> UpsertSettingAsync(
        string key, UpdateSystemSettingRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var trimmedKey = (key ?? string.Empty).Trim();
        var value = (request.Value ?? string.Empty).Trim();

        if (trimmedKey.Length == 0 || value.Length == 0 || value.Length > 2000)
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["value"] = ["Setting key and value (max 2000 chars) are required."] });
        }

        ValidateSettingValue(trimmedKey, value);
        return await SaveSettingCoreAsync(trimmedKey, value, ct);
    }

    public async Task<EncryptionPolicyDto> GetEncryptionPolicyAsync(CancellationToken ct = default)
    {
        if (_policies is not null)
        {
            return await _policies.GetEncryptionPolicyAsync(ct);
        }

        var setting = await _gov.GetSettingAsync(EncryptionPolicyKey, ct);
        if (setting is not null)
        {
            var parsed = JsonSerializer.Deserialize<EncryptionPolicyDto>(setting.Value, JsonOpts);
            if (parsed is not null)
            {
                return parsed;
            }
        }

        return new EncryptionPolicyDto(_encryptionOptions.CurrentKekVersion, 90, true);
    }

    public async Task<EncryptionPolicyDto> UpdateEncryptionPolicyAsync(
        EncryptionPolicyDto request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateEncryptionPolicy(request);
        var json = JsonSerializer.Serialize(request, JsonOpts);
        await SaveSettingCoreAsync(EncryptionPolicyKey, json, ct);
        return request;
    }

    public async Task<BackupPolicyDto> GetBackupPolicyAsync(CancellationToken ct = default)
    {
        var setting = await _gov.GetSettingAsync(BackupPolicyKey, ct);
        if (setting is not null)
        {
            var parsed = JsonSerializer.Deserialize<BackupPolicyDto>(setting.Value, JsonOpts);
            if (parsed is not null)
            {
                return parsed;
            }
        }

        return new BackupPolicyDto(true, "0 2 * * *", 30, "ap-southeast-1", null);
    }

    public async Task<BackupPolicyDto> UpdateBackupPolicyAsync(
        BackupPolicyDto request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateBackupPolicy(request);
        var normalized = request with
        {
            Schedule = request.Schedule.Trim(),
            DestinationRegion = request.DestinationRegion.Trim(),
        };
        var json = JsonSerializer.Serialize(normalized, JsonOpts);
        await SaveSettingCoreAsync(BackupPolicyKey, json, ct);
        return normalized;
    }

    public async Task<DeadManSwitchPolicyDto> GetDeadManSwitchPolicyAsync(CancellationToken ct = default)
    {
        if (_policies is not null)
        {
            return await _policies.GetDeadManSwitchPolicyAsync(ct);
        }

        var setting = await _gov.GetSettingAsync(DeadManSwitchPolicyKey, ct);
        if (setting is not null)
        {
            var parsed = JsonSerializer.Deserialize<DeadManSwitchPolicyDto>(setting.Value, JsonOpts);
            if (parsed is not null)
            {
                return parsed;
            }
        }

        return new DeadManSwitchPolicyDto(
            _polOptions.DefaultFrequencyDays,
            _polOptions.DefaultGracePeriodDays,
            _polOptions.ReminderBeforeDays,
            _handoverOptions.ExecutorAcceptSlaDays,
            _handoverOptions.CoolingOffHours);
    }

    public async Task<DeadManSwitchPolicyDto> UpdateDeadManSwitchPolicyAsync(
        DeadManSwitchPolicyDto request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateDeadManSwitchPolicy(request);
        var json = JsonSerializer.Serialize(request, JsonOpts);
        await SaveSettingCoreAsync(DeadManSwitchPolicyKey, json, ct);
        return request;
    }

    public async Task<PagedResult<SecurityAlertDto>> ListSecurityAlertsAsync(
        string? severity, string? status, int page, int pageSize, CancellationToken ct = default)
    {
        SecurityAlertSeverity? parsedSeverity = null;
        if (!string.IsNullOrWhiteSpace(severity))
        {
            var trimmed = severity.Trim();
            if (int.TryParse(trimmed, out _)
                || !Enum.TryParse<SecurityAlertSeverity>(trimmed, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["severity"] = ["Invalid alert severity."] });
            }

            parsedSeverity = parsed;
        }

        SecurityAlertStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            var trimmed = status.Trim();
            if (int.TryParse(trimmed, out _)
                || !Enum.TryParse<SecurityAlertStatus>(trimmed, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["status"] = ["Invalid alert status."] });
            }

            parsedStatus = parsed;
        }

        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize > 100 ? 100 : pageSize;

        var rows = await _gov.ListAlertsAsync(parsedSeverity, parsedStatus, safePage, safeSize, ct);
        var items = rows.Items.Select(MapAlert).ToList();
        return new PagedResult<SecurityAlertDto>(items, safePage, safeSize, rows.TotalCount);
    }

    public async Task<SecurityAlertDto> ResolveSecurityAlertAsync(
        long alertId, ResolveSecurityAlertRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        if (string.IsNullOrWhiteSpace(request.Note))
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["note"] = ["Resolution note is required."] });
        }

        var note = TextUtil.Truncate(request.Note.Trim(), 1000);

        return await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var alert = await _gov.GetAlertByIdAsync(alertId, token)
                ?? throw new NotFoundException("Security alert not found.");

            if (alert.Status == SecurityAlertStatus.Resolved)
            {
                throw new ConflictException("Security alert is already resolved.", "ALERT_ALREADY_RESOLVED");
            }

            var now = _clock.UtcNow;
            alert.Status = SecurityAlertStatus.Resolved;
            alert.ResolvedBy = actorId;
            alert.ResolvedAt = now;
            alert.ResolutionNote = note;

            _audit.Record(AuditActions.AdminSecurityAlertResolved, actorId, AuditResults.Success, "SecurityAlert", null);
            await _tx.SaveChangesAsync(token);

            await _gov.LoadAlertResolverAsync(alert, token);
            return MapAlert(alert);
        }, IsolationLevel.Serializable, ct));
    }

    public async Task<int> RunSecurityAlertScanAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var windowStart = now.AddHours(-1);

        var failedLogins = await _gov.GetAuditSpikesByUserAsync(
            [AuditActions.LoginFailed, AuditActions.TwoFactorFailed],
            AuditResults.Failure,
            windowStart,
            minCount: 5,
            ct);

        var bulkDownloads = await _gov.GetAuditSpikesByUserAsync(
            [AuditActions.DocumentDownloaded, AuditActions.BeneficiaryDocumentDownloaded, AuditActions.HandoverDocumentDownloaded],
            AuditResults.Success,
            windowStart,
            minCount: 20,
            ct);

        var repeatedDenied = await _gov.GetAuditSpikesByUserAsync(
            [
                AuditActions.HandoverDeathCertificateUploaded,
                AuditActions.HandoverDocumentUploaded,
                AuditActions.HandoverSubmitted,
                AuditActions.LegalApproved,
                AuditActions.LegalRejected,
                AuditActions.BeneficiaryAssetViewed,
            ],
            AuditResults.Denied,
            windowStart,
            minCount: 5,
            ct);

        var created = 0;

        await _tx.ExecuteAsync(async token =>
        {
            foreach (var spike in failedLogins)
            {
                if (!await _gov.HasOpenAlertAsync(RuleBruteForceLogin, spike.UserId, null, token))
                {
                    _gov.AddAlert(new SecurityAlert
                    {
                        RuleCode = RuleBruteForceLogin,
                        Severity = SecurityAlertSeverity.High,
                        Status = SecurityAlertStatus.Open,
                        UserId = spike.UserId,
                        Details = $"Detected {spike.EventCount} failed authentication attempts within the past hour.",
                    });
                    created++;
                }
            }

            foreach (var spike in bulkDownloads)
            {
                if (!await _gov.HasOpenAlertAsync(RuleBulkDownload, spike.UserId, null, token))
                {
                    _gov.AddAlert(new SecurityAlert
                    {
                        RuleCode = RuleBulkDownload,
                        Severity = SecurityAlertSeverity.Medium,
                        Status = SecurityAlertStatus.Open,
                        UserId = spike.UserId,
                        Details = $"Detected {spike.EventCount} document downloads within the past hour.",
                    });
                    created++;
                }
            }

            foreach (var spike in repeatedDenied)
            {
                if (!await _gov.HasOpenAlertAsync(RuleRepeatedDenied, spike.UserId, null, token))
                {
                    _gov.AddAlert(new SecurityAlert
                    {
                        RuleCode = RuleRepeatedDenied,
                        Severity = SecurityAlertSeverity.High,
                        Status = SecurityAlertStatus.Open,
                        UserId = spike.UserId,
                        Details = $"Detected {spike.EventCount} denied sensitive resource accesses within the past hour.",
                    });
                    created++;
                }
            }

            if (created > 0)
            {
                await _tx.SaveChangesAsync(token);
            }
        }, IsolationLevel.ReadCommitted, ct);

        return created;
    }

    public async Task<IReadOnlyList<IntegrationSettingDto>> ListIntegrationsAsync(CancellationToken ct = default)
    {
        var existing = (await _gov.ListIntegrationsAsync(ct))
            .ToDictionary(i => i.Code, StringComparer.OrdinalIgnoreCase);

        var now = _clock.UtcNow;
        var results = new List<IntegrationSettingDto>();
        foreach (var (code, meta0) in DefaultIntegrations)
        {
            var meta = ResolveMeta(code, meta0);
            if (existing.TryGetValue(code, out var row))
            {
                results.Add(MapIntegration(row));
            }
            else
            {
                results.Add(new IntegrationSettingDto(code, meta.DisplayName, meta.Provider, true, null, "NotChecked"));
            }
        }

        foreach (var extra in existing.Values.Where(v => !DefaultIntegrations.ContainsKey(v.Code)))
        {
            results.Add(MapIntegration(extra));
        }

        _ = now;
        return results;
    }

    public async Task<IntegrationCheckResultDto> CheckIntegrationAsync(string code, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        var key = (code ?? string.Empty).Trim().ToLowerInvariant();
        if (!DefaultIntegrations.TryGetValue(key, out var staticMeta))
        {
            throw new NotFoundException("Integration provider not found.");
        }

        var defaultMeta = ResolveMeta(key, staticMeta);

        var now = _clock.UtcNow;
        var healthy = true;
        var statusText = "Healthy";
        var message = $"{defaultMeta.DisplayName} ({defaultMeta.Provider}) connectivity check succeeded.";

        if (key == "digital-signature")
        {
            var probe = "%PDF-1.7\nprobe"u8.ToArray();
            var hash = Rules.FileValidationRules.ComputeSha256Hex(probe);
            var verifyResult = await _signatureService.VerifyDocumentSignatureAsync(
                probe, "probe.pdf", "application/pdf", hash, "HealthCheck", ct);
            healthy = verifyResult.Valid;
            statusText = healthy ? "Healthy" : "Degraded";
            message = $"Provider {verifyResult.Provider} verified sample digest with {verifyResult.Algorithm}.";
        }

        if (key == "email")
        {
            var result = _emailChecker is null
                ? new EmailConnectivityResult(false, "NotConfigured", "Email connectivity checker is not available.")
                : await _emailChecker.CheckAsync(ct);
            healthy = result.Healthy;
            statusText = result.Status;
            message = result.Message;
        }

        await _tx.ExecuteAsync(async token =>
        {
            var setting = await _gov.GetIntegrationAsync(key, token);
            if (setting is null)
            {
                setting = new IntegrationSetting
                {
                    Code = key,
                    DisplayName = defaultMeta.DisplayName,
                    Provider = defaultMeta.Provider,
                    IsEnabled = true,
                    LastCheckedAt = now,
                    LastCheckStatus = statusText,
                };
                _gov.AddIntegration(setting);
            }
            else
            {
                setting.LastCheckedAt = now;
                setting.LastCheckStatus = statusText;
            }

            _audit.Record(AuditActions.AdminIntegrationChecked, actorId, AuditResults.Success, "IntegrationSetting", null);
            await _tx.SaveChangesAsync(token);
        }, IsolationLevel.ReadCommitted, ct);

        return new IntegrationCheckResultDto(key, defaultMeta.Provider, healthy, statusText, message, now);
    }

    private (string DisplayName, string Provider) ResolveMeta(string code, (string DisplayName, string Provider) meta)
        => code == "email" && _emailChecker?.Describe() is { } provider ? (meta.DisplayName, provider) : meta;

    private async Task<SystemSettingDto> SaveSettingCoreAsync(string key, string value, CancellationToken ct)
    {
        var actorId = RequireUserId();
        return await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var setting = await _gov.GetSettingAsync(key, token);
            if (setting is null)
            {
                setting = new SystemSetting
                {
                    Key = key,
                    Value = value,
                    UpdatedBy = actorId,
                };
                _gov.AddSetting(setting);
            }
            else
            {
                setting.Value = value;
                setting.UpdatedBy = actorId;
            }

            _audit.Record(AuditActions.AdminSettingChanged, actorId, AuditResults.Success, "SystemSetting", null);
            await _tx.SaveChangesAsync(token);

            return new SystemSettingDto(setting.Key, setting.Value, setting.UpdatedBy, setting.UpdatedAt);
        }, IsolationLevel.Serializable, ct));
    }

    private static void ValidateSettingValue(string key, string value)
    {
        switch (key)
        {
            case EncryptionPolicyKey:
                var enc = DeserializeOrThrow<EncryptionPolicyDto>(value);
                ValidateEncryptionPolicy(enc);
                break;
            case BackupPolicyKey:
                var bak = DeserializeOrThrow<BackupPolicyDto>(value);
                ValidateBackupPolicy(bak);
                break;
            case DeadManSwitchPolicyKey:
                var dms = DeserializeOrThrow<DeadManSwitchPolicyDto>(value);
                ValidateDeadManSwitchPolicy(dms);
                break;
            case "handover.coolingOffHours":
                if (!int.TryParse(value, out var cooling) || cooling is < 0 or > 720)
                {
                    throw InvalidSetting("CoolingOffHours must be an integer between 0 and 720.");
                }
                break;
            case "handover.executorAcceptSlaDays":
                if (!int.TryParse(value, out var sla) || sla is < 1 or > 90)
                {
                    throw InvalidSetting("ExecutorAcceptSlaDays must be an integer between 1 and 90.");
                }
                break;
            case "handover.executorMaxActiveCases":
            case "handover.legalMaxActiveCases":
                if (!int.TryParse(value, out var cap) || cap is < 1 or > 100)
                {
                    throw InvalidSetting("Capacity must be an integer between 1 and 100.");
                }
                break;
            default:
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["key"] = [$"Unsupported system setting key '{key}'."] });
        }
    }

    private static T DeserializeOrThrow<T>(string raw)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(raw, JsonOpts) ?? throw InvalidSetting("JSON body cannot be null.");
        }
        catch (JsonException)
        {
            throw InvalidSetting("Setting value is not valid JSON for this policy.");
        }
    }

    private static void ValidateEncryptionPolicy(EncryptionPolicyDto dto)
    {
        if (dto.ActiveKekVersion < 1 || dto.KeyRotationDays is < 1 or > 3650)
        {
            throw InvalidSetting("ActiveKekVersion must be >= 1 and KeyRotationDays between 1 and 3650.");
        }
    }

    private static void ValidateBackupPolicy(BackupPolicyDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Schedule)
            || string.IsNullOrWhiteSpace(dto.DestinationRegion)
            || dto.RetentionDays is < 1 or > 3650)
        {
            throw InvalidSetting("Backup schedule, destinationRegion, and retentionDays (1-3650) are required.");
        }
    }

    private static void ValidateDeadManSwitchPolicy(DeadManSwitchPolicyDto dto)
    {
        if (dto.DefaultFrequencyDays is < 1 or > 365
            || dto.DefaultGracePeriodDays is < 1 or > 180
            || dto.ReminderBeforeDays is < 1 or > 60
            || dto.ExecutorAcceptSlaDays is < 1 or > 90
            || dto.CoolingOffHours is < 0 or > 720)
        {
            throw InvalidSetting("Dead-man switch policy thresholds are out of allowed bounds.");
        }
    }

    private static ValidationException InvalidSetting(string message)
        => new("One or more validation errors occurred.",
            new Dictionary<string, string[]> { ["value"] = [message] });

    private int RequireUserId()
        => _currentUser.UserId ?? throw new ForbiddenException("Authenticated user context is missing.");

    private static SecurityAlertDto MapAlert(SecurityAlert a)
        => new(
            a.AlertId,
            a.RuleCode,
            a.Severity.ToString(),
            a.Status.ToString(),
            a.UserId,
            a.User?.Email,
            a.VaultId,
            a.Details,
            a.CreatedAt,
            a.ResolvedBy,
            a.ResolvedByNavigation?.FullName,
            a.ResolvedAt,
            a.ResolutionNote);

    private static IntegrationSettingDto MapIntegration(IntegrationSetting i)
        => new(i.Code, i.DisplayName, i.Provider, i.IsEnabled, i.LastCheckedAt, i.LastCheckStatus);
}
