using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Workflow;

/// <summary>
/// Shared transactional release routine invoked when the Executor releases an approved handover case
/// to beneficiaries.
/// </summary>
internal static class HandoverReleaseHelper
{
    public static async Task<int> ReleaseGrantsInTransactionAsync(
        IHandoverRequestRepository handoverRequests,
        INotificationService notifications,
        IAuditService audit,
        HandoverRequest handover,
        IReadOnlyList<BeneficiaryAssignment> activeAllocations,
        int? actorUserId,
        string actorRole,
        DateTime now,
        string historyReason,
        List<EmailMessage> emails,
        CancellationToken ct)
    {
        var fromStatus = handover.Status;
        var releasedStatus = HandoverStateMachine.EnsureCanTransition(fromStatus, HandoverAction.ReleaseGrants);
        handover.Status = releasedStatus;
        handover.ReleasedAt = now;
        handover.Vault.Status = VaultStatus.Released;

        handoverRequests.AddStatusHistory(new HandoverStatusHistory
        {
            RequestId = handover.RequestId,
            FromStatus = fromStatus,
            ToStatus = releasedStatus,
            Action = nameof(HandoverAction.ReleaseGrants),
            ActorUserId = actorUserId,
            ActorRole = actorRole,
            Reason = historyReason,
            OccurredAt = now,
        });

        var existingAssignmentIds = await handoverRequests.GetExistingCaseAssignmentIdsAsync(handover.RequestId, ct);
        var grantsCreated = 0;
        foreach (var allocation in activeAllocations)
        {
            if (existingAssignmentIds.Contains(allocation.AssignmentId))
            {
                continue;
            }

            handoverRequests.AddCase(new HandoverCase
            {
                RequestId = handover.RequestId,
                AssignmentId = allocation.AssignmentId,
                Status = HandoverCaseStatus.In_Progress,
                GrantedAt = now,
            });
            grantsCreated++;
        }

        audit.Record(AuditActions.HandoverReleased, actorUserId, AuditResults.Success, "HandoverRequest", handover.RequestId);

        AddReleaseNotifications(notifications, handover, activeAllocations, emails);
        return grantsCreated;
    }

    private static void AddReleaseNotifications(
        INotificationService notifications,
        HandoverRequest handover,
        IReadOnlyList<BeneficiaryAssignment> activeAllocations,
        List<EmailMessage> emails)
    {
        var executorMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been released to beneficiaries.";
        if (handover.ExecutorId.HasValue)
        {
            notifications.AddInApp(
                handover.ExecutorId.Value,
                "HandoverReleased",
                "Handover case released",
                executorMsg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(handover.Executor?.Email))
            {
                emails.Add(notifications.CreateEmail(
                    handover.Executor.Email,
                    $"Handover case {handover.CaseNumber} released",
                    executorMsg));
            }
        }

        var ownerMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been released to beneficiaries by the executor.";
        notifications.AddInApp(
            handover.Vault.OwnerId,
            "HandoverReleased",
            "Handover case released",
            ownerMsg,
            "HandoverRequest",
            handover.RequestId);

        if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
        {
            emails.Add(notifications.CreateEmail(
                handover.Vault.Owner.Email,
                $"Handover case {handover.CaseNumber} released",
                ownerMsg));
        }

        var distinctBeneficiaries = activeAllocations
            .GroupBy(a => a.BeneficiaryId)
            .Select(g => g.First().Beneficiary);

        foreach (var beneficiary in distinctBeneficiaries)
        {
            if (beneficiary is null)
            {
                continue;
            }

            var benMsg = $"Inheritance access has been granted for vault '{handover.Vault.VaultName}' (case {handover.CaseNumber}). Please complete step-up verification to access your allocated assets.";
            notifications.AddInApp(
                beneficiary.UserId,
                "InheritanceGranted",
                "Inheritance access granted",
                benMsg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(beneficiary.Email))
            {
                emails.Add(notifications.CreateEmail(
                    beneficiary.Email,
                    $"Inheritance access granted for vault '{handover.Vault.VaultName}'",
                    benMsg));
            }
        }
    }
}
