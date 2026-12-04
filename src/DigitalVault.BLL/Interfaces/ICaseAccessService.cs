using DigitalVault.DAL.Entities;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Centralizes resource-scoped access checks and Denied audit recording for handover cases.</summary>
public interface ICaseAccessService
{
    Task<HandoverRequest> GetForAssignedExecutorAsync(
        int caseId,
        int actorUserId,
        bool requireActiveAssignment = true,
        string? deniedAuditAction = null,
        CancellationToken ct = default);

    Task<HandoverRequest> GetDetailForAssignedExecutorAsync(
        int caseId,
        int actorUserId,
        bool requireActiveAssignment = false,
        string? deniedAuditAction = null,
        CancellationToken ct = default);

    Task<HandoverRequest> GetForTimelineAsync(
        int caseId,
        int actorUserId,
        IReadOnlyCollection<string> actorRoles,
        CancellationToken ct = default);

    Task<HandoverRequest> GetForConversationAsync(
        int caseId,
        int actorUserId,
        CancellationToken ct = default);

    Task<HandoverRequest> GetForConversationAsync(
        int caseId,
        int actorUserId,
        string? deniedAuditAction,
        CancellationToken ct = default);

    Task RecordDeniedAuditAsync(
        string action,
        int? actorUserId,
        int? caseId,
        CancellationToken ct = default);
}
