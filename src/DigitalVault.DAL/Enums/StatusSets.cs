namespace DigitalVault.DAL.Enums;

/// <summary>Named groups of statuses shared by filtered unique indexes (DAL) and business rules (BLL).</summary>
public static class StatusSets
{
    /// <summary>An executor assignment that still occupies the vault's single "open" slot.</summary>
    public static readonly IReadOnlyList<ExecutorAssignmentStatus> OpenExecutorAssignment =
        [ExecutorAssignmentStatus.Pending, ExecutorAssignmentStatus.Active];

    /// <summary>A handover request that is still in flight (at most one per vault).</summary>
    public static readonly IReadOnlyList<HandoverRequestStatus> OpenHandoverRequest =
    [
        HandoverRequestStatus.Pending_Executor,
        HandoverRequestStatus.Draft,
        HandoverRequestStatus.Pending_Legal,
        HandoverRequestStatus.Additional_Info,
        HandoverRequestStatus.Approved,
        HandoverRequestStatus.In_Progress,
    ];

    /// <summary>A handover request that reached a final state.</summary>
    public static readonly IReadOnlyList<HandoverRequestStatus> TerminalHandoverRequest =
    [
        HandoverRequestStatus.Completed,
        HandoverRequestStatus.Rejected,
        HandoverRequestStatus.Declined,
        HandoverRequestStatus.Cancelled,
    ];
}
