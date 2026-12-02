using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>
/// Sign-in with a Google ID token. The identity is matched by (Google, sub) first, never by email alone. An existing
/// account is linked only when Google says the email is verified, and a pre-registered but unverified account is
/// stripped of everything the registrant set before it is handed to the Google identity.
/// </summary>
public sealed class GoogleAuthService : IGoogleAuthService
{
    private const int Attempts = 10;
    private const string DuplicateDataCode = "DUPLICATE_DATA";

    private readonly IGoogleTokenValidator _validator;
    private readonly GoogleOptions _options;
    private readonly IUserRepository _users;
    private readonly IExternalLoginRepository _externalLogins;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly IOtpChallengeRepository _otpChallenges;
    private readonly ITwoFactorRepository _twoFactors;
    private readonly ILoginChallengeRepository _loginChallenges;
    private readonly SignInCoordinator _signIn;
    private readonly SessionIssuer _sessions;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _mail;
    private readonly IClock _clock;

    public GoogleAuthService(
        IGoogleTokenValidator validator,
        IOptions<GoogleOptions> options,
        IUserRepository users,
        IExternalLoginRepository externalLogins,
        IRefreshTokenRepository refreshTokens,
        IOtpChallengeRepository otpChallenges,
        ITwoFactorRepository twoFactors,
        ILoginChallengeRepository loginChallenges,
        SignInCoordinator signIn,
        SessionIssuer sessions,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher mail,
        IClock clock)
    {
        _validator = validator;
        _options = options.Value;
        _users = users;
        _externalLogins = externalLogins;
        _refreshTokens = refreshTokens;
        _otpChallenges = otpChallenges;
        _twoFactors = twoFactors;
        _loginChallenges = loginChallenges;
        _signIn = signIn;
        _sessions = sessions;
        _audit = audit;
        _tx = tx;
        _mail = mail;
        _clock = clock;
    }

    private enum Outcome
    {
        SignedIn,
        Disabled,
        EmailNotVerified,
        AccountMismatch,
    }

    private sealed record Attempt(Outcome Outcome, LoginResult? Result = null, EmailMessage? ChallengeMail = null, EmailMessage? LinkNotice = null);

    public async Task<LoginResult> LoginAsync(GoogleLoginRequest request, CancellationToken ct = default)
    {
        if (!_options.IsConfigured)
        {
            throw new ServiceUnavailableException("Google sign-in is not configured.", "GOOGLE_LOGIN_NOT_CONFIGURED");
        }

        var identity = await _validator.ValidateAsync(request.IdToken ?? string.Empty, ct);
        var email = identity is null ? string.Empty : EmailNormalizer.Normalize(identity.Email);
        if (identity is null || !identity.EmailVerified || string.IsNullOrWhiteSpace(identity.Subject)
            || identity.Subject.Length > 255 || !EmailNormalizer.IsPlausible(email))
        {
            throw new AuthenticationFailedException("The Google token is invalid.", "INVALID_GOOGLE_TOKEN");
        }

        var attempt = await RunAsync(identity.Subject, email, identity.Name, ct);

        if (attempt.ChallengeMail is not null) _mail.Enqueue(attempt.ChallengeMail);
        if (attempt.LinkNotice is not null) _mail.Enqueue(attempt.LinkNotice);

        return attempt.Outcome switch
        {
            Outcome.SignedIn => attempt.Result!,
            Outcome.Disabled => throw new AuthenticationFailedException("The account is disabled.", "ACCOUNT_DISABLED"),
            Outcome.AccountMismatch => throw new ConflictException(
                "This account is already linked to a different Google account.", "GOOGLE_ACCOUNT_MISMATCH"),
            _ => throw new AuthenticationFailedException("The email address has not been verified.", "EMAIL_NOT_VERIFIED"),
        };
    }

    /// <summary>
    /// Concurrent first sign-ins race on the unique indexes (email, provider+subject). The loser sees a conflict, re-runs and
    /// now finds the winner's rows, so neither a duplicate account nor a 500 can result.
    /// </summary>
    private async Task<Attempt> RunAsync(string subject, string email, string? name, CancellationToken ct)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                return await _tx.ExecuteAsync(token => ApplyAsync(subject, email, name, token), ct: ct);
            }
            catch (ConflictException ex) when ((ex.Code == DuplicateDataCode || ConcurrencyRetry.IsConcurrencyConflict(ex)) && i + 1 < Attempts)
            {
                // Retry on a cleared change tracker, after a short jitter so contenders do not collide in lockstep.
                await Task.Delay(Random.Shared.Next(5, 40), ct);
            }
        }
    }

    private async Task<Attempt> ApplyAsync(string subject, string email, string? name, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        User? user;
        EmailMessage? linkNotice = null;

        var link = await _externalLogins.GetBySubjectAsync(ExternalLogin.GoogleProvider, subject, ct);
        if (link is not null)
        {
            user = await _users.GetByIdForUpdateAsync(link.UserId, ct);
            if (user is null)
            {
                return new Attempt(Outcome.Disabled); // cannot happen (cascade), but fail closed
            }
        }
        else
        {
            user = await _users.GetByEmailForLoginAsync(email, ct);
            if (user is null)
            {
                user = await CreateOwnerAsync(subject, email, name, ct);
            }
            else
            {
                if (user.Status is UserStatus.Locked or UserStatus.Disabled)
                {
                    _audit.Record(AuditActions.LoginFailed, user.UserId, false, user.UserId);
                    return new Attempt(Outcome.Disabled);
                }

                var existing = await _externalLogins.GetForUserAsync(user.UserId, ExternalLogin.GoogleProvider, ct);
                if (existing is not null && !string.Equals(existing.ProviderSubject, subject, StringComparison.Ordinal))
                {
                    // A different Google subject for an account that already has one: never relink silently.
                    _audit.Record(AuditActions.LoginFailed, user.UserId, false, user.UserId);
                    return new Attempt(Outcome.AccountMismatch);
                }

                // The same subject can already be linked here when a concurrent request committed between the two reads.
                if (existing is null)
                {
                    if (user.Status == UserStatus.PendingVerification)
                    {
                        await ClearPendingAccountAsync(user, name, now, ct);
                    }
                    else
                    {
                        linkNotice = Mails.GoogleLinkedNotice(user.Email);
                    }

                    AddLink(user, subject, now);
                }
            }
        }

        if (user.Status == UserStatus.PendingVerification)
        {
            return new Attempt(Outcome.EmailNotVerified);
        }

        if (user.Status != UserStatus.Active)
        {
            _audit.Record(AuditActions.LoginFailed, user.UserId, false, user.UserId);
            return new Attempt(Outcome.Disabled);
        }

        var signIn = await _signIn.BeginAsync(user, passwordProven: false, now, ct);
        return new Attempt(Outcome.SignedIn, signIn.Result, signIn.Mail, linkNotice);
    }

    private async Task<User> CreateOwnerAsync(string subject, string email, string? name, CancellationToken ct)
    {
        var ownerRole = await _users.GetRoleByNameAsync(RoleNames.Owner, ct)
            ?? throw new InvalidOperationException("The Owner role is not seeded.");
        var fullName = (name ?? string.Empty).Replace(" ", string.Empty).Trim();
        if (fullName.Length == 0)
        {
            fullName = email[..email.IndexOf('@')];
        }

        var user = new User
        {
            FullName = TextUtil.Truncate(fullName, 100),
            Email = email,
            Status = UserStatus.Active, // Google has verified the address; the account has no password
            SecurityStamp = Guid.NewGuid(),
        };
        user.Roles.Add(ownerRole);
        _users.Add(user);
        await _tx.SaveChangesAsync(ct); // assigns UserId for the link and the audit entries

        AddLink(user, subject, _clock.UtcNow);
        _audit.Record(AuditActions.Registered, user.UserId, true, user.UserId);
        return user;
    }

    private void AddLink(User user, string subject, DateTime now)
    {
        _externalLogins.Add(new ExternalLogin
        {
            UserId = user.UserId,
            Provider = ExternalLogin.GoogleProvider,
            ProviderSubject = subject,
            CreatedAt = now,
        });
        _audit.Record(AuditActions.GoogleLinked, user.UserId, true, user.UserId);
    }

    /// <summary>
    /// Somebody else may have pre-registered this address (with a password they know) and never proved they own it. Before the
    /// real owner's Google identity takes the account over, everything the registrant could rely on is removed.
    /// </summary>
    private async Task ClearPendingAccountAsync(User user, string? googleName, DateTime now, CancellationToken ct)
    {
        if (user.Authentication is { } auth)
        {
            _users.RemoveAuthentication(auth);
            user.Authentication = null;
        }

        var factors = await _twoFactors.GetAllAsync(user.UserId, ct);
        _twoFactors.RemoveRange(factors);
        _twoFactors.RemoveRecoveryCodes(await _twoFactors.GetRecoveryCodesAsync(user.UserId, ct));

        foreach (var token in await _refreshTokens.GetUnrevokedByUserAsync(user.UserId, ct))
        {
            token.RevokedAt = now;
            token.RevokedReason = RefreshTokenRevokedReason.PasswordReset;
        }

        foreach (var otp in await _otpChallenges.GetAllUnconsumedForUserAsync(user.UserId, ct))
        {
            otp.ConsumedAt = now;
        }

        foreach (var challenge in await _loginChallenges.GetUnconsumedForUserAsync(user.UserId, ct))
        {
            challenge.ConsumedAt = now;
        }

        user.SecurityStamp = Guid.NewGuid();
        user.Status = UserStatus.Active;
        if (!string.IsNullOrWhiteSpace(googleName))
        {
            var trimmed = googleName.Replace(" ", string.Empty).Trim();
            if (trimmed.Length > 0)
            {
                user.FullName = TextUtil.Truncate(trimmed, 100);
            }
        }

        _audit.Record(AuditActions.PendingAccountCleared, user.UserId, true, user.UserId);

        // Write the removals now: the sign-in that follows reads the second-factor table and must not see the old rows.
        await _tx.SaveChangesAsync(ct);
    }
}
