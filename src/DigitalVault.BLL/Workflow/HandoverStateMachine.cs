using DigitalVault.BLL.Exceptions;
using DigitalVault.DAL.Enums;

namespace DigitalVault.BLL.Workflow;

public enum HandoverAction
{
    OpenPendingExecutor,
    OpenCollectingEvidence,
    ExecutorAccept,
    ExecutorDecline,
    ExecutorDeclineReassign,
    ExecutorTimeout,
    ExecutorTimeoutReassign,
    AdminReassignExecutor,
    SubmitForLegalReview,
    VerifierApprove,
    VerifierRequestInfo,
    VerifierReject,
    ReleaseGrants,
    CompleteHandover,
    OwnerHalt,
    AdminCancel,
}

/// <summary>
/// Central transition table for <see cref="HandoverRequestStatus"/> matching docs/architecture/handover-workflow.md.
/// </summary>
public static class HandoverStateMachine
{
    private const string InvalidStateCode = "HANDOVER_INVALID_STATE";

    /// <summary>Submit/approve need at least one Active evidence document (not necessarily a death certificate).</summary>
    public const string EvidenceRequiredCode = "EVIDENCE_REQUIRED";

    private static readonly IReadOnlyDictionary<HandoverAction, HandoverRequestStatus> OpenTransitions =
        new Dictionary<HandoverAction, HandoverRequestStatus>
        {
            [HandoverAction.OpenPendingExecutor] = HandoverRequestStatus.Pending_Executor,
            [HandoverAction.OpenCollectingEvidence] = HandoverRequestStatus.Draft,
        };

    private static readonly IReadOnlyDictionary<(HandoverRequestStatus From, HandoverAction Action), HandoverRequestStatus> Transitions =
        new Dictionary<(HandoverRequestStatus, HandoverAction), HandoverRequestStatus>
        {
            // Pending_Executor (PendingExecutorAcceptance)
            [(HandoverRequestStatus.Pending_Executor, HandoverAction.ExecutorAccept)] = HandoverRequestStatus.Draft,
            [(HandoverRequestStatus.Pending_Executor, HandoverAction.ExecutorDecline)] = HandoverRequestStatus.Declined,
            [(HandoverRequestStatus.Pending_Executor, HandoverAction.ExecutorDeclineReassign)] = HandoverRequestStatus.Pending_Executor,
            [(HandoverRequestStatus.Pending_Executor, HandoverAction.ExecutorTimeout)] = HandoverRequestStatus.Declined,
            [(HandoverRequestStatus.Pending_Executor, HandoverAction.ExecutorTimeoutReassign)] = HandoverRequestStatus.Pending_Executor,
            [(HandoverRequestStatus.Pending_Executor, HandoverAction.AdminReassignExecutor)] = HandoverRequestStatus.Pending_Executor,
            [(HandoverRequestStatus.Pending_Executor, HandoverAction.OwnerHalt)] = HandoverRequestStatus.Cancelled,
            [(HandoverRequestStatus.Pending_Executor, HandoverAction.AdminCancel)] = HandoverRequestStatus.Cancelled,

            // Draft (CollectingEvidence)
            [(HandoverRequestStatus.Draft, HandoverAction.SubmitForLegalReview)] = HandoverRequestStatus.Pending_Legal,
            [(HandoverRequestStatus.Draft, HandoverAction.AdminReassignExecutor)] = HandoverRequestStatus.Pending_Executor,
            [(HandoverRequestStatus.Draft, HandoverAction.OwnerHalt)] = HandoverRequestStatus.Cancelled,
            [(HandoverRequestStatus.Draft, HandoverAction.AdminCancel)] = HandoverRequestStatus.Cancelled,

            // Pending_Legal (PendingLegalReview)
            [(HandoverRequestStatus.Pending_Legal, HandoverAction.VerifierApprove)] = HandoverRequestStatus.Approved,
            [(HandoverRequestStatus.Pending_Legal, HandoverAction.VerifierRequestInfo)] = HandoverRequestStatus.Additional_Info,
            [(HandoverRequestStatus.Pending_Legal, HandoverAction.VerifierReject)] = HandoverRequestStatus.Rejected,
            [(HandoverRequestStatus.Pending_Legal, HandoverAction.OwnerHalt)] = HandoverRequestStatus.Cancelled,
            [(HandoverRequestStatus.Pending_Legal, HandoverAction.AdminCancel)] = HandoverRequestStatus.Cancelled,

            // Additional_Info (AdditionalInfoRequested)
            [(HandoverRequestStatus.Additional_Info, HandoverAction.SubmitForLegalReview)] = HandoverRequestStatus.Pending_Legal,
            [(HandoverRequestStatus.Additional_Info, HandoverAction.AdminReassignExecutor)] = HandoverRequestStatus.Pending_Executor,
            [(HandoverRequestStatus.Additional_Info, HandoverAction.OwnerHalt)] = HandoverRequestStatus.Cancelled,
            [(HandoverRequestStatus.Additional_Info, HandoverAction.AdminCancel)] = HandoverRequestStatus.Cancelled,

            // Approved
            [(HandoverRequestStatus.Approved, HandoverAction.ReleaseGrants)] = HandoverRequestStatus.In_Progress,
            [(HandoverRequestStatus.Approved, HandoverAction.OwnerHalt)] = HandoverRequestStatus.Cancelled,
            [(HandoverRequestStatus.Approved, HandoverAction.AdminCancel)] = HandoverRequestStatus.Cancelled,

            // In_Progress (Released)
            [(HandoverRequestStatus.In_Progress, HandoverAction.CompleteHandover)] = HandoverRequestStatus.Completed,
            [(HandoverRequestStatus.In_Progress, HandoverAction.AdminCancel)] = HandoverRequestStatus.Cancelled,
        };

    public static bool CanOpen(HandoverAction action) => OpenTransitions.ContainsKey(action);

    public static HandoverRequestStatus EnsureCanOpen(HandoverAction action)
    {
        if (!OpenTransitions.TryGetValue(action, out var initial))
        {
            throw new ConflictException(
                $"Action '{action}' cannot open a new handover request.",
                InvalidStateCode);
        }

        return initial;
    }

    public static bool CanTransition(HandoverRequestStatus current, HandoverAction action)
        => Transitions.ContainsKey((current, action));

    public static bool TryGetNextStatus(
        HandoverRequestStatus current, HandoverAction action, out HandoverRequestStatus next)
        => Transitions.TryGetValue((current, action), out next);

    public static HandoverRequestStatus EnsureCanTransition(HandoverRequestStatus current, HandoverAction action)
    {
        if (!Transitions.TryGetValue((current, action), out var next))
        {
            throw new ConflictException(
                $"Action '{action}' is not allowed when the handover request is in status '{current}'.",
                InvalidStateCode);
        }

        return next;
    }

    public static bool CanUploadEvidence(HandoverRequestStatus current)
        => current is HandoverRequestStatus.Draft or HandoverRequestStatus.Additional_Info;

    public static void EnsureCanUploadEvidence(HandoverRequestStatus current)
    {
        if (!CanUploadEvidence(current))
        {
            throw new ConflictException(
                $"Evidence cannot be uploaded when the handover request is in status '{current}'.",
                InvalidStateCode);
        }
    }

    public static bool IsTerminal(HandoverRequestStatus status)
        => StatusSets.TerminalHandoverRequest.Contains(status);

    public static IReadOnlyList<HandoverAction> GetAllowedActions(HandoverRequestStatus current)
        => Transitions.Keys
            .Where(k => k.From == current)
            .Select(k => k.Action)
            .ToArray();
}
