using DigitalVault.BLL.DTOs.Account;
using DigitalVault.BLL.DTOs.Auth;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Profile, password and session management of the authenticated caller. The actor always comes from the JWT.</summary>
public interface IAccountService
{
    Task<ProfileDto> GetProfileAsync(CancellationToken ct = default);

    Task<ProfileDto> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct = default);

    /// <summary>Revokes every session, rotates the security stamp and returns a fresh token pair for the caller.</summary>
    /// <exception cref="Exceptions.ValidationException">INVALID_PASSWORD (counts toward lockout), PASSWORD_UNCHANGED.</exception>
    /// <exception cref="Exceptions.ConflictException">PASSWORD_NOT_SET.</exception>
    Task<TokenResponse> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default);

    /// <summary>Mails a code to an account that has no password yet.</summary>
    /// <exception cref="Exceptions.ConflictException">PASSWORD_ALREADY_SET.</exception>
    Task RequestSetPasswordCodeAsync(CancellationToken ct = default);

    /// <exception cref="Exceptions.ValidationException">INVALID_OTP.</exception>
    /// <exception cref="Exceptions.ConflictException">PASSWORD_ALREADY_SET.</exception>
    Task<TokenResponse> SetPasswordAsync(SetPasswordRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<SessionDto>> GetSessionsAsync(CancellationToken ct = default);

    /// <exception cref="Exceptions.NotFoundException">The session does not exist or is not the caller's.</exception>
    Task RevokeSessionAsync(Guid sessionId, CancellationToken ct = default);
}

/// <summary>Enabling, inspecting and disabling two-factor authentication for the caller.</summary>
public interface ITwoFactorService
{
    Task<TwoFactorStatusDto> GetStatusAsync(CancellationToken ct = default);

    /// <exception cref="Exceptions.ConflictException">TWO_FACTOR_ALREADY_ENABLED.</exception>
    /// <exception cref="Exceptions.ValidationException">INVALID_PASSWORD.</exception>
    Task<TotpSetupResponse> SetupTotpAsync(TotpSetupRequest? request, CancellationToken ct = default);

    /// <exception cref="Exceptions.ValidationException">INVALID_TWO_FACTOR_CODE, TOTP_SETUP_REQUIRED.</exception>
    Task<EnableTwoFactorResponse> EnableTotpAsync(TwoFactorEnableRequest request, CancellationToken ct = default);

    /// <exception cref="Exceptions.ConflictException">TWO_FACTOR_ALREADY_ENABLED.</exception>
    Task SetupEmailAsync(CancellationToken ct = default);

    /// <exception cref="Exceptions.ValidationException">INVALID_TWO_FACTOR_CODE.</exception>
    Task<EnableTwoFactorResponse> EnableEmailAsync(TwoFactorEnableRequest request, CancellationToken ct = default);

    /// <summary>Mails the code needed to disable an Email-method second factor.</summary>
    /// <exception cref="Exceptions.ConflictException">TWO_FACTOR_NOT_ENABLED, TWO_FACTOR_NOT_EMAIL.</exception>
    Task RequestDisableCodeAsync(CancellationToken ct = default);

    /// <exception cref="Exceptions.ValidationException">INVALID_PASSWORD, INVALID_TWO_FACTOR_CODE.</exception>
    /// <exception cref="Exceptions.ConflictException">TWO_FACTOR_NOT_ENABLED.</exception>
    Task<TokenResponse> DisableAsync(DisableTwoFactorRequest request, CancellationToken ct = default);
}
