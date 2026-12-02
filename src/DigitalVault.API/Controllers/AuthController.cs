using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly IAuthService _auth;
    private readonly IGoogleAuthService _google;

    public AuthController(IAuthService auth, IGoogleAuthService google)
    {
        _auth = auth;
        _google = google;
    }

    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<RegisterResponse>> Register(RegisterRequest request, CancellationToken ct)
        => StatusCode(StatusCodes.Status201Created, await _auth.RegisterAsync(request, ct));

    [HttpPost("verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest request, CancellationToken ct)
    {
        await _auth.VerifyEmailAsync(request, ct);
        return NoContent();
    }

    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> ResendVerification(ResendVerificationRequest request, CancellationToken ct)
    {
        await _auth.ResendVerificationAsync(request, ct);
        return NoContent();
    }

    /// <summary>200 with tokens, or 202 with a 2FA challenge (no tokens) when the account has two-factor authentication.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<TwoFactorChallengeResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
        => ToHttp(await _auth.LoginAsync(request, ct));

    [HttpPost("2fa/verify")]
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    public async Task<ActionResult<TokenResponse>> VerifyTwoFactor(TwoFactorVerifyRequest request, CancellationToken ct)
        => Ok(await _auth.VerifyTwoFactorAsync(request, ct));

    [HttpPost("2fa/resend")]
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> ResendTwoFactor(TwoFactorResendRequest request, CancellationToken ct)
    {
        await _auth.ResendTwoFactorAsync(request, ct);
        return NoContent();
    }

    /// <summary>200 with tokens, or 202 with a 2FA challenge. 503 GOOGLE_LOGIN_NOT_CONFIGURED when no client id is set.</summary>
    [HttpPost("google")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<TwoFactorChallengeResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Google(GoogleLoginRequest request, CancellationToken ct)
        => ToHttp(await _google.LoginAsync(request, ct));

    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<TokenResponse>> Refresh(RefreshTokenRequest request, CancellationToken ct)
        => Ok(await _auth.RefreshAsync(request, ct));

    [HttpPost("logout")]
    [Authorize]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Logout(RefreshTokenRequest request, CancellationToken ct)
    {
        await _auth.LogoutAsync(request, ct);
        return NoContent();
    }

    /// <summary>Always 204, whether or not the email belongs to an account.</summary>
    [HttpPost("password/forgot")]
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken ct)
    {
        await _auth.ForgotPasswordAsync(request, ct);
        return NoContent();
    }

    [HttpPost("password/reset")]
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        await _auth.ResetPasswordAsync(request, ct);
        return NoContent();
    }

    private IActionResult ToHttp(LoginResult result)
        => result.Challenge is { } challenge ? StatusCode(StatusCodes.Status202Accepted, challenge) : Ok(result.Tokens);
}
