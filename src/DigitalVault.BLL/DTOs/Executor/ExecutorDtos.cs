using DigitalVault.BLL.DTOs.Invitations;

namespace DigitalVault.BLL.DTOs.Executor;

public sealed record NominateExecutorRequest(int ExecutorUserId);

public sealed record DeclineAssignmentRequest(string Reason);

/// <summary>Publicly selectable executor candidate (no email or phone exposed).</summary>
public sealed record EligibleExecutorDto(int UserId, string FullName);

public sealed record ExecutorAssignmentDto(
    int AssignmentId,
    int VaultId,
    string VaultName,
    int OwnerId,
    string OwnerName,
    int ExecutorId,
    string ExecutorName,
    string Status,
    string AssignmentMethod,
    int? CandidatePoolSize,
    int? AssignedByUserId,
    DateTime AssignedAt,
    DateTime? AcceptDeadline,
    DateTime? RespondedAt,
    DateTime? EndedAt,
    string? EndReason);

public sealed record VaultExecutorDto(
    int VaultId,
    string VaultName,
    ExecutorAssignmentDto? Current,
    IReadOnlyList<ExecutorAssignmentDto> History,
    ExecutorInvitationDto? PendingInvitation = null,
    ExecutorInvitationDto? LatestInvitation = null);
