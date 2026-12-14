namespace DigitalVault.BLL.DTOs.Invitations;

public sealed record InviteExecutorRequest(string Email);

/// <summary>An executor invitation as the Owner sees it. <c>Status</c> shows Expired once a Pending row is past its expiry.</summary>
public sealed record ExecutorInvitationDto(
    int Id,
    string Email,
    string Status,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    DateTime? RespondedAt);

public sealed record LookupInvitationRequest(string Token);

/// <summary>What the landing page shows before login (the email is masked).</summary>
public sealed record InvitationLookupDto(
    int Id,
    string Type,
    string OwnerName,
    string VaultName,
    string MaskedEmail,
    string Status,
    DateTime ExpiresAt);

/// <summary>A Pending, not expired invitation addressed to the signed-in user's email.</summary>
public sealed record MyInvitationDto(
    int Id,
    string Type,
    string OwnerName,
    string VaultName,
    string Status,
    DateTime CreatedAt,
    DateTime ExpiresAt);

public sealed record AcceptInvitationResultDto(
    int InvitationId,
    string Status,
    int VaultId,
    string VaultName,
    int ExecutorAssignmentId);

public sealed record DeclineInvitationResultDto(
    int InvitationId,
    string Status,
    int VaultId,
    string VaultName);
