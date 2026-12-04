using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Access;

public sealed class CaseAccessService : ICaseAccessService
{
    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly IExecutorAssignmentRepository _assignments;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;

    public CaseAccessService(
        IHandoverRequestRepository handoverRequests,
        IExecutorAssignmentRepository assignments,
        IAuditService audit,
        ITransactionManager tx)
    {
        _handoverRequests = handoverRequests;
        _assignments = assignments;
        _audit = audit;
        _tx = tx;
    }

    public async Task<HandoverRequest> GetForAssignedExecutorAsync(
        int caseId,
        int actorUserId,
        bool requireActiveAssignment = true,
        string? deniedAuditAction = null,
        CancellationToken ct = default)
    {
        var handover = await _handoverRequests.GetByIdForExecutorAsync(caseId, actorUserId, ct);
        return await EnsureExecutorAssignedAsync(
            handover, caseId, actorUserId, requireActiveAssignment, deniedAuditAction, ct);
    }

    public async Task<HandoverRequest> GetDetailForAssignedExecutorAsync(
        int caseId,
        int actorUserId,
        bool requireActiveAssignment = false,
        string? deniedAuditAction = null,
        CancellationToken ct = default)
    {
        var handover = await _handoverRequests.GetDetailForExecutorAsync(caseId, actorUserId, ct);
        return await EnsureExecutorAssignedAsync(
            handover, caseId, actorUserId, requireActiveAssignment, deniedAuditAction, ct);
    }

    public async Task<HandoverRequest> GetForTimelineAsync(
        int caseId,
        int actorUserId,
        IReadOnlyCollection<string> actorRoles,
        CancellationToken ct = default)
    {
        var handover = await _handoverRequests.GetByIdForTimelineAsync(caseId, ct);
        if (handover is not null && await HasTimelineAccessAsync(handover, actorUserId, actorRoles, ct))
        {
            return handover;
        }

        await RecordDeniedAuditAsync("Handover.TimelineViewed", actorUserId, caseId, ct);
        throw new NotFoundException("The requested handover case was not found.");
    }

    public Task<HandoverRequest> GetForConversationAsync(
        int caseId,
        int actorUserId,
        CancellationToken ct = default)
        => GetForConversationAsync(caseId, actorUserId, "Handover.ConversationAccessed", ct);

    public async Task<HandoverRequest> GetForConversationAsync(
        int caseId,
        int actorUserId,
        string? deniedAuditAction,
        CancellationToken ct = default)
    {
        var handover = await _handoverRequests.GetByIdForConversationAsync(caseId, ct);
        if (handover is not null && await HasConversationAccessAsync(handover, actorUserId, ct))
        {
            return handover;
        }

        if (!string.IsNullOrWhiteSpace(deniedAuditAction))
        {
            await RecordDeniedAuditAsync(deniedAuditAction, actorUserId, caseId, ct);
        }

        throw new NotFoundException("The requested handover case was not found.");
    }

    public async Task RecordDeniedAuditAsync(
        string action,
        int? actorUserId,
        int? caseId,
        CancellationToken ct = default)
    {
        if (_tx.HasActiveTransaction)
        {
            _audit.Record(action, actorUserId, AuditResults.Denied, "HandoverRequest", caseId);
            return;
        }

        await _tx.ExecuteAsync(_ =>
        {
            _audit.Record(action, actorUserId, AuditResults.Denied, "HandoverRequest", caseId);
            return Task.CompletedTask;
        }, IsolationLevel.ReadCommitted, ct);
    }

    private async Task<HandoverRequest> EnsureExecutorAssignedAsync(
        HandoverRequest? handover,
        int caseId,
        int actorUserId,
        bool requireActiveAssignment,
        string? deniedAuditAction,
        CancellationToken ct)
    {
        if (handover is null)
        {
            if (deniedAuditAction is not null)
            {
                await RecordDeniedAuditAsync(deniedAuditAction, actorUserId, caseId, ct);
            }

            throw new NotFoundException("The requested handover case was not found.");
        }

        if (StatusSets.OpenHandoverRequest.Contains(handover.Status))
        {
            var assignment = await _assignments.GetOpenByVaultAsync(handover.VaultId, ct);
            var isAuthorized = assignment is not null
                && assignment.ExecutorId == actorUserId
                && (requireActiveAssignment
                    ? assignment.Status == ExecutorAssignmentStatus.Active
                    : StatusSets.OpenExecutorAssignment.Contains(assignment.Status));

            if (!isAuthorized)
            {
                if (deniedAuditAction is not null)
                {
                    await RecordDeniedAuditAsync(deniedAuditAction, actorUserId, caseId, ct);
                }

                throw new NotFoundException("The requested handover case was not found.");
            }
        }

        return handover;
    }

    private async Task<bool> HasTimelineAccessAsync(
        HandoverRequest handover,
        int actorUserId,
        IReadOnlyCollection<string> actorRoles,
        CancellationToken ct)
    {
        if (actorRoles.Contains(RoleNames.Admin, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        if (actorRoles.Contains(RoleNames.Owner, StringComparer.OrdinalIgnoreCase)
            && handover.Vault.OwnerId == actorUserId)
        {
            return true;
        }

        if (actorRoles.Contains(RoleNames.LegalVerifier, StringComparer.OrdinalIgnoreCase)
            && handover.LegalVerifications.Any(v => v.VerifierId == actorUserId))
        {
            return true;
        }

        if (actorRoles.Contains(RoleNames.Executor, StringComparer.OrdinalIgnoreCase)
            && handover.ExecutorId == actorUserId)
        {
            if (StatusSets.TerminalHandoverRequest.Contains(handover.Status))
            {
                return true;
            }

            var assignment = await _assignments.GetOpenByVaultAsync(handover.VaultId, ct);
            if (assignment is not null && assignment.ExecutorId == actorUserId)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> HasConversationAccessAsync(
        HandoverRequest handover,
        int actorUserId,
        CancellationToken ct)
    {
        if (handover.LegalVerifications.Any(v => v.VerifierId == actorUserId))
        {
            return true;
        }

        if (handover.ExecutorId == actorUserId)
        {
            if (StatusSets.TerminalHandoverRequest.Contains(handover.Status))
            {
                return true;
            }

            var assignment = await _assignments.GetOpenByVaultAsync(handover.VaultId, ct);
            return assignment is not null
                && assignment.ExecutorId == actorUserId
                && assignment.Status == ExecutorAssignmentStatus.Active;
        }

        return false;
    }
}
