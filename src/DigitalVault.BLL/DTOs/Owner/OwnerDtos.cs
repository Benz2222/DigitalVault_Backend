namespace DigitalVault.BLL.DTOs.Owner;

/// <param name="Status">Active, Warning, Triggered or Paused. Before the first confirmation: defaults, with null dates.</param>
public sealed record ProofOfLifeDto(int IntervalDays, int GraceDays, DateTime? LastConfirmedAt, DateTime? NextDueAt, string Status);

public sealed record UpdateProofOfLifeSettingsRequest(int IntervalDays, int GraceDays);

/// <summary>One of the caller's own audit rows.</summary>
public sealed record ActivityEntryDto(long Id, DateTime Timestamp, string Action, string? EntityType, int? EntityId, string Result, string? IpAddress);

/// <summary>One audit row about a vault. Only the actor's name is shown (no email, no IP address).</summary>
public sealed record AccessLogEntryDto(long Id, DateTime Timestamp, string Action, string? EntityType, int? EntityId, string Result, int? ActorUserId, string? ActorName);

/// <param name="Method">OwnerNominated, SystemRandom or AdminReassigned.</param>
/// <param name="Status">Pending, Active, Declined, Revoked, Replaced or Completed.</param>
public sealed record ExecutorAssignmentDto(
    int Id,
    int ExecutorId,
    string ExecutorName,
    string Method,
    string Status,
    DateTime AssignedAt,
    DateTime? RespondedAt,
    DateTime? EndedAt);

/// <summary><c>Current</c> is the Pending/Active assignment (null when none); <c>History</c> is every other assignment, newest first.</summary>
public sealed record VaultExecutorDto(ExecutorAssignmentDto? Current, IReadOnlyList<ExecutorAssignmentDto> History);

/// <summary>A handover case (request) on one of the Owner's vaults: status and times only.</summary>
public sealed record OwnerHandoverCaseDto(
    int Id,
    int VaultId,
    string VaultName,
    string RequestType,
    string Status,
    DateTime InitiatedAt,
    DateTime? SubmittedAt,
    DateTime? CompletedAt);
