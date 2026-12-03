using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>Audit action names used by the authentication module.</summary>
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

    public const string VaultCreated = "Vault.Created";
    public const string VaultUpdated = "Vault.Updated";
    public const string VaultDeleted = "Vault.Deleted";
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
        => _repository.Add(new AuditLog
        {
            UserId = userId,
            Action = action,
            EntityType = entityId is null ? null : entityType ?? "User",
            EntityId = entityId,
            Ipaddress = Truncate(_currentUser.IpAddress, 45),
            Result = success ? "Success" : "Failure",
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
