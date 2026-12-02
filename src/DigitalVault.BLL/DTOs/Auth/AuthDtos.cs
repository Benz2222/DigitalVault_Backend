namespace DigitalVault.BLL.DTOs.Auth;

/// <summary>Registration input. Any role sent by the client is ignored: new accounts are always Owners.</summary>
public sealed record RegisterRequest(string FullName, string Email, string Password);

public sealed record RegisterResponse(int UserId, string Status);

public sealed record VerifyEmailRequest(string Email, string Code);

public sealed record ResendVerificationRequest(string Email);

public sealed record LoginRequest(string Email, string Password);

/// <summary>Used by both refresh and logout.</summary>
public sealed record RefreshTokenRequest(string RefreshToken);

public sealed record UserDto(int Id, string FullName, string Email, IReadOnlyList<string> Roles);

public sealed record TokenResponse(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt,
    UserDto User);

public sealed record ForgotPasswordRequest(string Email);

public sealed record ResetPasswordRequest(string Email, string Code, string NewPassword);

public sealed record TwoFactorVerifyRequest(string ChallengeId, string Code);

public sealed record TwoFactorResendRequest(string ChallengeId);

public sealed record GoogleLoginRequest(string IdToken);

/// <summary>Second step required: no tokens yet. <c>Method</c> is <c>Totp</c> or <c>Email</c>.</summary>
public sealed record TwoFactorChallengeResponse(string ChallengeId, string Method);

/// <summary>Outcome of a sign-in: exactly one of the two is set (tokens, or a 2FA challenge answered with HTTP 202).</summary>
public sealed record LoginResult(TokenResponse? Tokens, TwoFactorChallengeResponse? Challenge);
