using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Security;

namespace DigitalVault.BLL.DTOs.Account;

/// <summary>Profile of the caller. <c>HasPassword</c> is false for accounts that only sign in with Google.</summary>
public sealed record ProfileDto(
    int Id,
    string FullName,
    string Email,
    string? Phone,
    [property: ApiValues(ApiValueSets.Roles)]
    IReadOnlyList<string> Roles,
    bool HasPassword,
    bool TwoFactorEnabled,
    [property: ApiValues(ApiValueSets.TwoFactorMethods)]
    string? TwoFactorMethod,
    bool GoogleLinked);

/// <summary>Email and roles are deliberately absent: they are never client-editable.</summary>
public sealed record UpdateProfileRequest(string FullName, string? Phone);

public sealed record ChangePasswordRequest([property: ApiString(PasswordPolicy.MaxLength)] string CurrentPassword, [property: ApiString(PasswordPolicy.MaxLength, MinLength = PasswordPolicy.MinLength, Description = PasswordPolicy.NewPasswordDescription)] string NewPassword);

public sealed record SetPasswordRequest(string Code, [property: ApiString(PasswordPolicy.MaxLength, MinLength = PasswordPolicy.MinLength, Description = PasswordPolicy.NewPasswordDescription)] string NewPassword);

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
    [property: ApiValues(ApiValueSets.TwoFactorMethods)]
    string? Method,
    int RecoveryCodesRemaining,
    bool TotpSetupPending);

/// <summary>Password is required only when the account has one (Google-only accounts send none).</summary>
public sealed record TotpSetupRequest([property: ApiString(PasswordPolicy.MaxLength)] string? Password);

public sealed record TotpSetupResponse(string OtpauthUri, string ManualKey);

public sealed record TwoFactorEnableRequest(string Code);

/// <summary>Recovery codes are shown exactly once. Existing sessions are replaced, so a fresh token pair is returned.</summary>
public sealed record EnableTwoFactorResponse(IReadOnlyList<string> RecoveryCodes, TokenResponse Tokens);

/// <summary>Password only when the account has one; code is a current TOTP/email code or a recovery code.</summary>
public sealed record DisableTwoFactorRequest([property: ApiString(PasswordPolicy.MaxLength)] string? Password, [property: ApiString(32, Description = "6-digit code, or a recovery code such as ABCDE-23456.")] string Code);
