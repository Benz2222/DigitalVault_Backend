using DigitalVault.API.Authorization;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DigitalVault.API.Controllers;

[ApiController]
[Route("api/v1/admin")]
[Authorize(Policy = Policies.RequireAdmin)]
public sealed class AdminController : ControllerBase
{
    private readonly IAdminUserService _users;
    private readonly IAdminHandoverService _handovers;
    private readonly IAdminGovernanceService _governance;
    private readonly IAdminAuditService _audit;

    public AdminController(
        IAdminUserService users,
        IAdminHandoverService handovers,
        IAdminGovernanceService governance,
        IAdminAuditService audit)
    {
        _users = users;
        _handovers = handovers;
        _governance = governance;
        _audit = audit;
    }

    // ---- Users & Roles (ADM-1)

    [HttpGet("users")]
    public async Task<ActionResult<PagedResult<AdminUserSummaryDto>>> ListUsers(
        [FromQuery] AdminUserFilterQuery query, CancellationToken ct)
        => Ok(await _users.ListUsersAsync(query.Role, query.Status, query.Search, query.Page, query.PageSize, ct));

    [HttpGet("users/{userId:int}")]
    public async Task<ActionResult<AdminUserDetailDto>> GetUser(int userId, CancellationToken ct)
        => Ok(await _users.GetUserAsync(userId, ct));

    [HttpPost("users")]
    public async Task<ActionResult<AdminUserDetailDto>> CreateUser(
        CreateAdminUserRequest request, CancellationToken ct)
    {
        var dto = await _users.CreateUserAsync(request, ct);
        return CreatedAtAction(nameof(GetUser), new { userId = dto.UserId }, dto);
    }

    [HttpPut("users/{userId:int}")]
    public async Task<ActionResult<AdminUserDetailDto>> UpdateUser(
        int userId, UpdateAdminUserRequest request, CancellationToken ct)
        => Ok(await _users.UpdateUserAsync(userId, request, ct));

    [HttpDelete("users/{userId:int}")]
    public async Task<IActionResult> DeleteUser(int userId, CancellationToken ct)
    {
        await _users.DeleteUserAsync(userId, ct);
        return NoContent();
    }

    [HttpPost("users/{userId:int}/reset-password")]
    public async Task<IActionResult> ResetUserPassword(int userId, CancellationToken ct)
    {
        await _users.ResetUserPasswordAsync(userId, ct);
        return NoContent();
    }

    [HttpPut("users/{userId:int}/roles")]
    public async Task<ActionResult<AdminUserDetailDto>> UpdateRoles(
        int userId, UpdateUserRolesRequest request, CancellationToken ct)
        => Ok(await _users.UpdateRolesAsync(userId, request, ct));

    [HttpPost("users/{userId:int}/lock")]
    public async Task<ActionResult<AdminUserDetailDto>> LockUser(
        int userId, LockUserRequest request, CancellationToken ct)
        => Ok(await _users.LockUserAsync(userId, request, ct));

    [HttpPost("users/{userId:int}/unlock")]
    public async Task<ActionResult<AdminUserDetailDto>> UnlockUser(int userId, CancellationToken ct)
        => Ok(await _users.UnlockUserAsync(userId, ct));

    [HttpPut("users/{userId:int}/professional-profile")]
    public async Task<ActionResult<ProfessionalProfileDto>> UpdateProfessionalProfile(
        int userId, UpdateProfessionalProfileRequest request, CancellationToken ct)
        => Ok(await _users.UpdateProfessionalProfileAsync(userId, request, ct));

    // ---- Handover Intervention

    [HttpGet("handover-cases")]
    public async Task<ActionResult<PagedResult<HandoverCaseSummaryDto>>> ListCases(
        [FromQuery] HandoverCaseFilterQuery query, CancellationToken ct)
        => Ok(await _handovers.ListCasesAsync(query.Status, query.Page, query.PageSize, ct));

    [HttpGet("handover-cases/{caseId:int}")]
    public async Task<ActionResult<HandoverCaseDetailDto>> GetCaseDetail(int caseId, CancellationToken ct)
        => Ok(await _handovers.GetCaseDetailAsync(caseId, ct));

    [HttpPost("handover-cases/{caseId:int}/reassign-executor")]
    public async Task<ActionResult<HandoverCaseSummaryDto>> ReassignExecutor(
        int caseId, AdminReassignExecutorRequest request, CancellationToken ct)
        => Ok(await _handovers.ReassignExecutorAsync(caseId, request, ct));

    [HttpPost("handover-cases/{caseId:int}/reassign-verifier")]
    public async Task<ActionResult<HandoverCaseSummaryDto>> ReassignVerifier(
        int caseId, AdminReassignVerifierRequest request, CancellationToken ct)
        => Ok(await _handovers.ReassignVerifierAsync(caseId, request, ct));

    [HttpPost("handover-cases/{caseId:int}/cancel")]
    public async Task<ActionResult<HandoverCaseSummaryDto>> CancelCase(
        int caseId, AdminCancelCaseRequest request, CancellationToken ct)
        => Ok(await _handovers.CancelCaseAsync(caseId, request, ct));

    // ---- Governance, Policies & Stats (ADM-1..4)

    [HttpGet("stats")]
    public async Task<ActionResult<AdminStatsDto>> GetStats(CancellationToken ct)
        => Ok(await _governance.GetStatsAsync(ct));

    [HttpGet("rbac-matrix")]
    public ActionResult<IReadOnlyList<RbacRolePermissionDto>> GetRbacMatrix()
        => Ok(_governance.GetRbacMatrix());

    [HttpGet("settings")]
    public async Task<ActionResult<IReadOnlyList<SystemSettingDto>>> ListSettings(CancellationToken ct)
        => Ok(await _governance.ListSettingsAsync(ct));

    [HttpPut("settings/{key}")]
    public async Task<ActionResult<SystemSettingDto>> UpsertSetting(
        string key, UpdateSystemSettingRequest request, CancellationToken ct)
        => Ok(await _governance.UpsertSettingAsync(key, request, ct));

    [HttpGet("settings/encryption")]
    public async Task<ActionResult<EncryptionPolicyDto>> GetEncryptionPolicy(CancellationToken ct)
        => Ok(await _governance.GetEncryptionPolicyAsync(ct));

    [HttpPut("settings/encryption")]
    public async Task<ActionResult<EncryptionPolicyDto>> UpdateEncryptionPolicy(
        EncryptionPolicyDto request, CancellationToken ct)
        => Ok(await _governance.UpdateEncryptionPolicyAsync(request, ct));

    [HttpGet("settings/backup")]
    public async Task<ActionResult<BackupPolicyDto>> GetBackupPolicy(CancellationToken ct)
        => Ok(await _governance.GetBackupPolicyAsync(ct));

    [HttpPut("settings/backup")]
    public async Task<ActionResult<BackupPolicyDto>> UpdateBackupPolicy(
        BackupPolicyDto request, CancellationToken ct)
        => Ok(await _governance.UpdateBackupPolicyAsync(request, ct));

    [HttpGet("settings/dead-man-switch")]
    public async Task<ActionResult<DeadManSwitchPolicyDto>> GetDeadManSwitchPolicy(CancellationToken ct)
        => Ok(await _governance.GetDeadManSwitchPolicyAsync(ct));

    [HttpPut("settings/dead-man-switch")]
    public async Task<ActionResult<DeadManSwitchPolicyDto>> UpdateDeadManSwitchPolicy(
        DeadManSwitchPolicyDto request, CancellationToken ct)
        => Ok(await _governance.UpdateDeadManSwitchPolicyAsync(request, ct));

    [HttpGet("security-alerts")]
    public async Task<ActionResult<PagedResult<SecurityAlertDto>>> ListSecurityAlerts(
        [FromQuery] SecurityAlertFilterQuery query, CancellationToken ct)
        => Ok(await _governance.ListSecurityAlertsAsync(query.Severity, query.Status, query.Page, query.PageSize, ct));

    [HttpPost("security-alerts/{alertId:long}/resolve")]
    public async Task<ActionResult<SecurityAlertDto>> ResolveSecurityAlert(
        long alertId, ResolveSecurityAlertRequest request, CancellationToken ct)
        => Ok(await _governance.ResolveSecurityAlertAsync(alertId, request, ct));

    [HttpGet("integrations")]
    public async Task<ActionResult<IReadOnlyList<IntegrationSettingDto>>> ListIntegrations(CancellationToken ct)
        => Ok(await _governance.ListIntegrationsAsync(ct));

    [HttpPost("integrations/{code}/check")]
    public async Task<ActionResult<IntegrationCheckResultDto>> CheckIntegration(string code, CancellationToken ct)
        => Ok(await _governance.CheckIntegrationAsync(code, ct));

    // ---- Audit Logs (§13)

    [HttpGet("audit-logs")]
    public async Task<ActionResult<PagedResult<AdminAuditLogDto>>> ListAuditLogs(
        [FromQuery] AdminAuditLogFilterQuery query, CancellationToken ct)
        => Ok(await _audit.ListAuditLogsAsync(
            query.ActorUserId,
            query.Action,
            query.EntityType,
            query.EntityId,
            query.Outcome,
            query.From,
            query.To,
            query.Page,
            query.PageSize,
            ct));

    [HttpGet("audit-logs/{id:long}")]
    public async Task<ActionResult<AdminAuditLogDto>> GetAuditLog(long id, CancellationToken ct)
        => Ok(await _audit.GetAuditLogAsync(id, ct));
}
