using DigitalVault.BLL.DTOs.Auth;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Registration, email verification, login (+2FA step), password recovery, refresh-token rotation and logout.</summary>
public interface IAuthService
{
    /// <exception cref="Exceptions.ConflictException">EMAIL_ALREADY_EXISTS.</exception>
    Task<RegisterResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default);

    /// <exception cref="Exceptions.ValidationException">INVALID_OTP (wrong, expired, exhausted or unknown email alike).</exception>
    Task VerifyEmailAsync(VerifyEmailRequest request, CancellationToken ct = default);

    /// <summary>Never reveals whether the email exists.</summary>
    Task ResendVerificationAsync(ResendVerificationRequest request, CancellationToken ct = default);

    /// <summary>Tokens, or a 2FA challenge when the account has two-factor authentication enabled.</summary>
    /// <exception cref="Exceptions.AuthenticationFailedException">INVALID_CREDENTIALS, ACCOUNT_LOCKED_OUT, EMAIL_NOT_VERIFIED, ACCOUNT_DISABLED.</exception>
    Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken ct = default);

    /// <summary>Completes a login challenge with a TOTP, an email code or a recovery code.</summary>
    /// <exception cref="Exceptions.AuthenticationFailedException">INVALID_TWO_FACTOR_CODE (uniform), ACCOUNT_LOCKED_OUT.</exception>
    Task<TokenResponse> VerifyTwoFactorAsync(TwoFactorVerifyRequest request, CancellationToken ct = default);

    /// <summary>Sends a new email code for an Email-method challenge. Always completes silently.</summary>
    Task ResendTwoFactorAsync(TwoFactorResendRequest request, CancellationToken ct = default);

    /// <summary>Always completes silently; a code is mailed only to an Active account (and only outside the cooldown).</summary>
    Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default);

    /// <exception cref="Exceptions.ValidationException">INVALID_OTP (uniform).</exception>
    Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default);

    /// <exception cref="Exceptions.AuthenticationFailedException">INVALID_REFRESH_TOKEN, REFRESH_TOKEN_REUSED.</exception>
    Task<TokenResponse> RefreshAsync(RefreshTokenRequest request, CancellationToken ct = default);

    /// <summary>Revokes the token family if the token belongs to the caller; otherwise does nothing.</summary>
    Task LogoutAsync(RefreshTokenRequest request, CancellationToken ct = default);
}

/// <summary>Sign-in with a Google ID token.</summary>
public interface IGoogleAuthService
{
    /// <exception cref="Exceptions.ServiceUnavailableException">GOOGLE_LOGIN_NOT_CONFIGURED.</exception>
    /// <exception cref="Exceptions.AuthenticationFailedException">INVALID_GOOGLE_TOKEN, ACCOUNT_DISABLED.</exception>
    Task<LoginResult> LoginAsync(GoogleLoginRequest request, CancellationToken ct = default);
}
