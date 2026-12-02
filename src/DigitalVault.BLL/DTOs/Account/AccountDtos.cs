using DigitalVault.BLL.DTOs.Auth;

namespace DigitalVault.BLL.DTOs.Account;

/// <summary>Profile of the caller. <c>HasPassword</c> is false for accounts that only sign in with Google.</summary>
public sealed record ProfileDto(
    int Id,
    string FullName,
    string Email,
    string? Phone,
    IReadOnlyList<string> Roles,
    bool HasPassword,
    bool TwoFactorEnabled,
    string? TwoFactorMethod,
    bool GoogleLinked);

/// <summary>Email and roles are deliberately absent: they are never client-editable.</summary>
public sealed record UpdateProfileRequest(string FullName, string? Phone);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record SetPasswordRequest(string Code, string NewPassword);

public sealed record SessionDto(
    Guid Id,
    string? Ip,
    string? UserAgent,
    DateTime CreatedAt,
    DateTime LastUsedAt,
    DateTime ExpiresAt,
    bool IsCurrent);

public sealed record TwoFactorStatusDto(
    bool Enabled,
    string? Method,
    int RecoveryCodesRemaining,
    bool TotpSetupPending);

/// <summary>Password is required only when the account has one (Google-only accounts send none).</summary>
public sealed record TotpSetupRequest(string? Password);

public sealed record TotpSetupResponse(string OtpauthUri, string ManualKey);

public sealed record TwoFactorEnableRequest(string Code);

/// <summary>Recovery codes are shown exactly once. Existing sessions are replaced, so a fresh token pair is returned.</summary>
public sealed record EnableTwoFactorResponse(IReadOnlyList<string> RecoveryCodes, TokenResponse Tokens);

/// <summary>Password only when the account has one; code is a current TOTP/email code or a recovery code.</summary>
public sealed record DisableTwoFactorRequest(string? Password, string Code);
