using System.Security.Cryptography;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>What a sign-in produced, plus the mail (email-code second factor) to send AFTER the commit.</summary>
public sealed record SignInOutcome(LoginResult Result, EmailMessage? Mail);

/// <summary>
/// The last step of every first-factor sign-in (password, Google): either issue a session, or - when the account has a
/// second factor - open a login challenge and issue no token. Runs inside the caller's transaction.
/// </summary>
public sealed class SignInCoordinator
{
    public const int ChallengeMinutes = 5;
    public const int MaxChallengeAttempts = 5;

    private readonly ITwoFactorRepository _twoFactors;
    private readonly ILoginChallengeRepository _challenges;
    private readonly IOtpService _otp;
    private readonly SessionIssuer _sessions;
    private readonly IAuditService _audit;

    public SignInCoordinator(
        ITwoFactorRepository twoFactors,
        ILoginChallengeRepository challenges,
        IOtpService otp,
        SessionIssuer sessions,
        IAuditService audit)
    {
        _twoFactors = twoFactors;
        _challenges = challenges;
        _otp = otp;
        _sessions = sessions;
        _audit = audit;
    }

    /// <param name="user">Tracked, Active, with Authentication (may be null) and Roles loaded.</param>
    /// <param name="passwordProven">True for a password sign-in: resets the failed-login counter when no second factor is needed.</param>
    public async Task<SignInOutcome> BeginAsync(User user, bool passwordProven, DateTime now, CancellationToken ct)
    {
        var factor = await _twoFactors.GetEnabledAsync(user.UserId, ct);
        if (factor is null)
        {
            if (user.Authentication is { } auth)
            {
                if (passwordProven)
                {
                    Lockout.Reset(auth);
                }

                auth.LastLoginAt = now;
            }

            var (tokens, _) = _sessions.Issue(user, Guid.NewGuid(), now);
            _audit.Record(AuditActions.LoginSucceeded, user.UserId, true, user.UserId);
            return new SignInOutcome(new LoginResult(tokens, null), null);
        }

        // The failed-login counter is NOT reset here: only a completed second step proves the whole sign-in.
        var rawId = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        _challenges.Add(new LoginChallenge
        {
            UserId = user.UserId,
            ChallengeHash = SecretHasher.Sha256Hex(rawId),
            Method = factor.Method,
            ExpiresAt = now.AddMinutes(ChallengeMinutes),
            AttemptCount = 0,
            SecurityStamp = user.SecurityStamp,
        });

        EmailMessage? mail = null;
        if (factor.Method == TwoFactorMethod.Email)
        {
            // Inside the resend cooldown no new code is issued: the still-valid one keeps working on this new challenge.
            if (!await _otp.HasLiveCodeInCooldownAsync(user.UserId, OtpPurpose.LoginTwoFactor, now, ct))
            {
                var code = await _otp.IssueAsync(user.UserId, OtpPurpose.LoginTwoFactor, now, ct);
                mail = Mails.TwoFactorLoginCode(user.Email, code);
            }
        }

        _audit.Record(AuditActions.TwoFactorChallengeIssued, user.UserId, true, user.UserId);
        return new SignInOutcome(new LoginResult(null, new TwoFactorChallengeResponse(rawId, factor.Method.ToString())), mail);
    }

    /// <summary>The second step succeeded: finish the sign-in.</summary>
    public TokenResponse Complete(User user, DateTime now)
    {
        if (user.Authentication is { } auth)
        {
            Lockout.Reset(auth);
            auth.LastLoginAt = now;
        }

        var (tokens, _) = _sessions.Issue(user, Guid.NewGuid(), now);
        _audit.Record(AuditActions.LoginSucceeded, user.UserId, true, user.UserId);
        return tokens;
    }
}
