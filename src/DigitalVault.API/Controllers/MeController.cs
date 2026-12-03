using DigitalVault.BLL.DTOs.Account;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

/// <summary>
/// The signed-in caller's own account. The user id always comes from the token, never from the route or body.
/// Changes that replace the security stamp return a fresh token pair, because every earlier access token stops working.
/// </summary>
[ApiController]
[Route("api/v1/me")]
[Authorize]
public sealed class MeController : ControllerBase
{
    private readonly IAccountService _account;
    private readonly ITwoFactorService _twoFactor;
    private readonly IActivityService _activity;

    public MeController(IAccountService account, ITwoFactorService twoFactor, IActivityService activity)
    {
        _account = account;
        _twoFactor = twoFactor;
        _activity = activity;
    }

    [HttpGet]
    public async Task<ActionResult<ProfileDto>> Get(CancellationToken ct) => Ok(await _account.GetProfileAsync(ct));

    [HttpPut]
    public async Task<ActionResult<ProfileDto>> Update(UpdateProfileRequest request, CancellationToken ct)
        => Ok(await _account.UpdateProfileAsync(request, ct));

    // ---------------- password

    [HttpPut("password")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<TokenResponse>> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
        => Ok(await _account.ChangePasswordAsync(request, ct));

    [HttpPost("password/request-code")]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> RequestSetPasswordCode(CancellationToken ct)
    {
        await _account.RequestSetPasswordCodeAsync(ct);
        return NoContent();
    }

    [HttpPost("password")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<TokenResponse>> SetPassword(SetPasswordRequest request, CancellationToken ct)
        => Ok(await _account.SetPasswordAsync(request, ct));

    // ---------------- two-factor

    [HttpGet("2fa")]
    public async Task<ActionResult<TwoFactorStatusDto>> TwoFactorStatus(CancellationToken ct)
        => Ok(await _twoFactor.GetStatusAsync(ct));

    [HttpPost("2fa/totp/setup")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<TotpSetupResponse>> SetupTotp(TotpSetupRequest? request, CancellationToken ct)
        => Ok(await _twoFactor.SetupTotpAsync(request, ct));

    [HttpPost("2fa/totp/enable")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<EnableTwoFactorResponse>> EnableTotp(TwoFactorEnableRequest request, CancellationToken ct)
        => Ok(await _twoFactor.EnableTotpAsync(request, ct));

    [HttpPost("2fa/email/setup")]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> SetupEmail(CancellationToken ct)
    {
        await _twoFactor.SetupEmailAsync(ct);
        return NoContent();
    }

    [HttpPost("2fa/email/enable")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<EnableTwoFactorResponse>> EnableEmail(TwoFactorEnableRequest request, CancellationToken ct)
        => Ok(await _twoFactor.EnableEmailAsync(request, ct));

    [HttpPost("2fa/disable/request-code")]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> RequestDisableCode(CancellationToken ct)
    {
        await _twoFactor.RequestDisableCodeAsync(ct);
        return NoContent();
    }

    [HttpPost("2fa/disable")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<TokenResponse>> DisableTwoFactor(DisableTwoFactorRequest request, CancellationToken ct)
        => Ok(await _twoFactor.DisableAsync(request, ct));

    // ---------------- sessions

    [HttpGet("sessions")]
    public async Task<ActionResult<IReadOnlyList<SessionDto>>> Sessions(CancellationToken ct)
        => Ok(await _account.GetSessionsAsync(ct));

    [HttpDelete("sessions/{sessionId:guid}")]
    [EnableRateLimiting("sensitive")]
    public async Task<IActionResult> RevokeSession(Guid sessionId, CancellationToken ct)
    {
        await _account.RevokeSessionAsync(sessionId, ct);
        return NoContent();
    }

    // ---------------- activity

    /// <summary>The caller's own audit rows, newest first.</summary>
    [HttpGet("activity")]
    public async Task<ActionResult<PagedResult<ActivityEntryDto>>> Activity([FromQuery] PagingQuery query, CancellationToken ct)
        => Ok(await _activity.GetMyActivityAsync(query.Page, query.PageSize, ct));
}
