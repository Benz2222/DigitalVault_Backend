using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>Standard outcome values stored in <see cref="AuditLog.Result"/>.</summary>
public static class AuditResults
{
    public const string Success = "Success";
    public const string Failure = "Failure";
    public const string Denied = "Denied";
}

/// <summary>Audit action names used across modules.</summary>
public static class AuditActions
{
    public const string Registered = "Auth.Registered";
    public const string EmailVerified = "Auth.EmailVerified";
    public const string LoginSucceeded = "Auth.LoginSucceeded";
    public const string LoginFailed = "Auth.LoginFailed";
    public const string LockedOut = "Auth.LockedOut";
    public const string LoggedOut = "Auth.LoggedOut";
    public const string RefreshTokenReuseDetected = "Auth.RefreshTokenReuseDetected";
    public const string PasswordResetRequested = "Auth.PasswordResetRequested";
    public const string PasswordReset = "Auth.PasswordReset";
    public const string PasswordChanged = "Auth.PasswordChanged";
    public const string PasswordSet = "Auth.PasswordSet";
    public const string ReauthenticationFailed = "Auth.ReauthenticationFailed";
    public const string TwoFactorChallengeIssued = "Auth.TwoFactorChallengeIssued";
    public const string TwoFactorFailed = "Auth.TwoFactorFailed";
    public const string RecoveryCodeUsed = "Auth.RecoveryCodeUsed";
    public const string TwoFactorSetupStarted = "Auth.TwoFactorSetupStarted";
    public const string TwoFactorEnabled = "Auth.TwoFactorEnabled";
    public const string TwoFactorDisabled = "Auth.TwoFactorDisabled";
    public const string SessionRevoked = "Auth.SessionRevoked";
    public const string GoogleLinked = "Auth.GoogleLinked";
    public const string PendingAccountCleared = "Auth.PendingAccountCleared";
    public const string ProfileUpdated = "User.ProfileUpdated";

    // Vault, Asset & Owner
    public const string VaultCreated = "Vault.Created";
    public const string VaultUpdated = "Vault.Updated";
    public const string VaultDeleted = "Vault.Deleted";
    public const string VaultClosed = "Vault.Closed";
    public const string AssetCreated = "Asset.Created";
    public const string AssetUpdated = "Asset.Updated";
    public const string AssetDeleted = "Asset.Deleted";
    public const string AssetSecretViewed = "Asset.SecretViewed";
    public const string AllocationCreated = "Allocation.Created";
    public const string AllocationUpdated = "Allocation.Updated";
    public const string AllocationRevoked = "Allocation.Revoked";
    public const string DocumentUploaded = "AssetDocument.Uploaded";
    public const string DocumentDownloaded = "AssetDocument.Downloaded";
    public const string DocumentDeleted = "AssetDocument.Removed";
    public const string VaultInstructionsUpdated = "Vault.InstructionsUpdated";
    public const string AssetInstructionsUpdated = "Asset.InstructionsUpdated";
    public const string ProofOfLifeConfirmed = "ProofOfLife.Confirmed";
    public const string ProofOfLifeSettingsUpdated = "ProofOfLife.SettingsUpdated";

    // Executor assignment
    public const string ExecutorNominated = "Executor.Nominated";
    public const string ExecutorRandomAssigned = "Executor.RandomAssigned";
    public const string ExecutorRandomAssignmentFailed = "Executor.RandomAssignmentFailed";
    public const string ExecutorAccepted = "Executor.Accepted";
    public const string ExecutorDeclined = "Executor.Declined";
    public const string ExecutorRevoked = "Executor.Revoked";
    public const string ExecutorReassigned = "Executor.Reassigned";
    public const string ExecutorTimedOut = "Executor.TimedOut";

    // Invitations (the token is never recorded)
    public const string InvitationCreated = "Invitation.Created";
    public const string InvitationRevoked = "Invitation.Revoked";
    public const string InvitationAccepted = "Invitation.Accepted";
    public const string InvitationDeclined = "Invitation.Declined";
    public const string InvitationExpired = "Invitation.Expired";

    // Handover workflow
    public const string HandoverOpened = "Handover.Opened";
    public const string HandoverAccepted = "Handover.Accepted";
    public const string HandoverDeclined = "Handover.Declined";
    public const string HandoverDeathCertificateUploaded = "Handover.DeathCertificateUploaded";
    public const string HandoverDocumentUploaded = "Handover.DocumentUploaded";
    public const string HandoverDocumentDownloaded = "Handover.DocumentDownloaded";
    public const string HandoverMessageSent = "Handover.MessageSent";
    public const string HandoverSubmitted = "Handover.Submitted";
    public const string HandoverReleased = "Handover.Released";
    public const string HandoverCompleted = "Handover.Completed";
    public const string HandoverHalted = "Handover.Halted";
    public const string HandoverCancelled = "Handover.Cancelled";

    // Legal verification & signing
    public const string LegalVerifierAssigned = "Legal.VerifierAssigned";
    public const string LegalVerifierAssignmentFailed = "Legal.VerifierAssignmentFailed";
    public const string LegalVerifierReassigned = "Legal.VerifierReassigned";
    public const string LegalApproved = "Legal.Approved";
    public const string LegalRejected = "Legal.Rejected";
    public const string LegalAdditionalInfoRequested = "Legal.AdditionalInfoRequested";
    public const string LegalSigned = "Legal.Signed";

    // Proof of life monitor
    public const string ProofOfLifeCheckedIn = "ProofOfLife.CheckedIn";
    public const string ProofOfLifeConfigUpdated = "ProofOfLife.ConfigUpdated";
    public const string ProofOfLifeReminderSent = "ProofOfLife.ReminderSent";
    public const string ProofOfLifeWarning = "ProofOfLife.Warning";
    public const string ProofOfLifeTriggered = "ProofOfLife.Triggered";

    // Beneficiary access
    public const string BeneficiaryGrantAccessed = "Beneficiary.GrantAccessed";
    public const string BeneficiaryAssetViewed = "Beneficiary.AssetViewed";
    public const string BeneficiaryDocumentDownloaded = "Beneficiary.DocumentDownloaded";
    public const string BeneficiaryReceiptConfirmed = "Beneficiary.ReceiptConfirmed";
    public const string BeneficiaryStepUpVerified = "Beneficiary.StepUpVerified";
    public const string BeneficiaryRemoved = "Beneficiary.Removed";

    // Admin governance & intervention
    public const string AdminUserCreated = "Admin.UserCreated";
    public const string AdminUserUpdated = "Admin.UserUpdated";
    public const string AdminPasswordResetRequested = "Admin.PasswordResetRequested";
    public const string AdminRolesChanged = "Admin.RolesChanged";
    public const string AdminUserLocked = "Admin.UserLocked";
    public const string AdminUserUnlocked = "Admin.UserUnlocked";
    public const string AdminUserDeleted = "Admin.UserDeleted";
    public const string AdminProfessionalProfileUpdated = "Admin.ProfessionalProfileUpdated";
    public const string AdminSettingChanged = "Admin.SettingChanged";
    public const string AdminCaseReassigned = "Admin.CaseReassigned";
    public const string AdminCaseCancelled = "Admin.CaseCancelled";
    public const string AdminSecurityAlertResolved = "Admin.SecurityAlertResolved";
    public const string AdminIntegrationChecked = "Admin.IntegrationChecked";

    // Payments
    public const string PaymentCreated = "Payment.Created";
    public const string PaymentSucceeded = "Payment.Succeeded";
    public const string PaymentFailed = "Payment.Failed";

    // Admin billing
    public const string AdminPlanCreated = "Admin.PlanCreated";
    public const string AdminPlanUpdated = "Admin.PlanUpdated";
    public const string AdminPlanActivated = "Admin.PlanActivated";
    public const string AdminPlanDeactivated = "Admin.PlanDeactivated";
    public const string AdminSubscriptionGranted = "Admin.SubscriptionGranted";
    public const string AdminSubscriptionExtended = "Admin.SubscriptionExtended";
    public const string AdminSubscriptionCancelled = "Admin.SubscriptionCancelled";
    public const string AdminVnPayChecked = "Admin.VnPayChecked";
}

public sealed class AuditService : IAuditService
{
    private readonly IAuditLogRepository _repository;
    private readonly ICurrentUser _currentUser;

    public AuditService(IAuditLogRepository repository, ICurrentUser currentUser)
    {
        _repository = repository;
        _currentUser = currentUser;
    }

    public void Record(string action, int? userId, bool success, int? entityId = null, string? entityType = null)
        => Record(action, userId, success ? AuditResults.Success : AuditResults.Failure, entityId is null ? null : entityType ?? "User", entityId);

    public void Record(string action, int? userId, string result, string? entityType, int? entityId)
        => Record(action, userId, result, entityType, entityId, null);

    public void Record(string action, int? userId, string result, string? entityType, int? entityId, string? details)
        => _repository.Add(new AuditLog
        {
            UserId = userId,
            Action = TextUtil.Truncate(action, 100),
            EntityType = TextUtil.TruncateOrNull(entityType, 50),
            EntityId = entityId,
            Ipaddress = Truncate(_currentUser.IpAddress, 45),
            Result = TextUtil.Truncate(result, 20),
            Details = TextUtil.TruncateOrNull(details, 1000),
        });

    private static string? Truncate(string? value, int max)
        => value is null ? null : TextUtil.Truncate(value, max);
}

public sealed class TokenValidationService : ITokenValidationService
{
    private readonly IUserRepository _users;
    private readonly IClock _clock;

    public TokenValidationService(IUserRepository users, IClock clock)
    {
        _users = users;
        _clock = clock;
    }

    public async Task<IReadOnlyList<string>?> ValidateAsync(int userId, Guid securityStamp, Guid sessionId, CancellationToken ct = default)
    {
        // One query: user state, roles and whether the session (refresh-token family) is still alive.
        var snapshot = await _users.GetAuthSnapshotAsync(userId, sessionId, _clock.UtcNow, ct);
        if (snapshot is null || snapshot.Status != UserStatus.Active || snapshot.SecurityStamp != securityStamp || !snapshot.SessionLive)
        {
            return null;
        }

        return snapshot.Roles;
    }
}
