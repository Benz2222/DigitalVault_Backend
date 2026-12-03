using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Workflow;

/// <summary>
/// Shared transactional release routine used both immediately upon legal approval (when CoolingOffHours &lt;= 0)
/// and by the background cooling-off job (when CoolingOffHours &gt; 0).
/// </summary>
internal static class HandoverReleaseHelper
{
    public static async Task<int> ReleaseGrantsInTransactionAsync(
        IHandoverRequestRepository handoverRequests,
        INotificationService notifications,
        IAuditService audit,
        HandoverRequest handover,
        IReadOnlyList<BeneficiaryAssignment> activeAllocations,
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
            ActorUserId = null,
            ActorRole = "System",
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

        audit.Record(AuditActions.HandoverReleased, null, AuditResults.Success, "HandoverRequest", handover.RequestId);

        AddReleaseNotifications(notifications, handover, activeAllocations, emails);
        return grantsCreated;
    }

    private static void AddReleaseNotifications(
        INotificationService notifications,
        HandoverRequest handover,
        IReadOnlyList<BeneficiaryAssignment> activeAllocations,
        List<EmailMessage> emails)
    {
        var executorMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been approved and released to beneficiaries.";
        if (handover.ExecutorId.HasValue)
        {
            notifications.AddInApp(
                handover.ExecutorId.Value,
                "HandoverReleased",
                "Handover case approved and released",
                executorMsg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(handover.Executor?.Email))
            {
                emails.Add(notifications.CreateEmail(
                    handover.Executor.Email,
                    $"Handover case {handover.CaseNumber} approved and released",
                    executorMsg));
            }
        }

        var ownerMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been legally approved and released.";
        notifications.AddInApp(
            handover.Vault.OwnerId,
            "HandoverReleased",
            "Handover case approved and released",
            ownerMsg,
            "HandoverRequest",
            handover.RequestId);

        if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
        {
            emails.Add(notifications.CreateEmail(
                handover.Vault.Owner.Email,
                $"Handover case {handover.CaseNumber} approved and released",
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
