using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Mapping;
using DigitalVault.BLL.Security;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Auth;

public sealed class AuthService : IAuthService
{
    private const int RetryAttempts = 8;
    private const string DuplicateDataCode = "DUPLICATE_DATA";

    private readonly IUserRepository _users;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly IPasswordService _passwords;
    private readonly IOtpService _otp;
    private readonly ITokenService _tokens;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _mail;
    private readonly SignInCoordinator _signIn;
    private readonly SessionIssuer _sessions;
    private readonly TwoFactorCodeChecker _codes;
    private readonly ILoginChallengeRepository _challenges;
    private readonly ITwoFactorRepository _twoFactors;
    private readonly IClock _clock;
    private readonly ICurrentUser _currentUser;

    public AuthService(
        IUserRepository users,
        IRefreshTokenRepository refreshTokens,
        IPasswordService passwords,
        IOtpService otp,
        ITokenService tokens,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher mail,
        SignInCoordinator signIn,
        SessionIssuer sessions,
        TwoFactorCodeChecker codes,
        ILoginChallengeRepository challenges,
        ITwoFactorRepository twoFactors,
        IClock clock,
        ICurrentUser currentUser)
    {
        _users = users;
        _refreshTokens = refreshTokens;
        _passwords = passwords;
        _otp = otp;
        _tokens = tokens;
        _audit = audit;
        _tx = tx;
        _mail = mail;
        _signIn = signIn;
        _sessions = sessions;
        _codes = codes;
        _challenges = challenges;
        _twoFactors = twoFactors;
        _clock = clock;
        _currentUser = currentUser;
    }

    // ------------------------------------------------------------------ register

    public async Task<RegisterResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
    {
        var email = EmailNormalizer.Normalize(request.Email);
        var fullName = (request.FullName ?? string.Empty).Trim();
        var errors = new Dictionary<string, string[]>();
        if (fullName.Length is 0 or > 100) errors["fullName"] = ["Full name is required (max 100 characters)."];
        if (!EmailNormalizer.IsPlausible(email)) errors["email"] = ["A valid email address (max 150 characters) is required."];
        var passwordErrors = PasswordPolicy.Validate(request.Password);
        if (passwordErrors.Count > 0) errors["password"] = passwordErrors.ToArray();
        if (errors.Count > 0)
        {
            throw new ValidationException("One or more validation errors occurred.", errors);
        }

        var passwordHash = _passwords.Hash(request.Password);

        (int UserId, string Code) registered;
        try
        {
            registered = await _tx.ExecuteAsync(async token =>
            {
                if (await _users.EmailExistsAsync(email, token))
                {
                    throw new ConflictException("An account with this email already exists.", "EMAIL_ALREADY_EXISTS");
                }

                var ownerRole = await _users.GetRoleByNameAsync(RoleNames.Owner, token)
                    ?? throw new InvalidOperationException("The Owner role is not seeded.");
                var now = _clock.UtcNow;

                var user = new User
                {
                    FullName = fullName,
                    Email = email,
                    Status = UserStatus.PendingVerification,
                    SecurityStamp = Guid.NewGuid(),
                    Authentication = new Authentication { PasswordHash = passwordHash },
                };
                user.Roles.Add(ownerRole);
                _users.Add(user);
                await _tx.SaveChangesAsync(token); // assigns UserId, which the OTP hash is bound to

                var code = await _otp.IssueAsync(user.UserId, OtpPurpose.EmailVerification, now, token);
                _audit.Record(AuditActions.Registered, user.UserId, true, user.UserId);
                return (user.UserId, code);
            }, ct: ct);
        }
        catch (ConflictException ex) when (ex.Code == DuplicateDataCode)
        {
            // Lost the race on the unique email index.
            throw new ConflictException("An account with this email already exists.", "EMAIL_ALREADY_EXISTS", ex);
        }

        _mail.Enqueue(Mails.Verification(email, registered.Code));
        return new RegisterResponse(registered.UserId, nameof(UserStatus.PendingVerification));
    }

    // ------------------------------------------------------------------ verify / resend

    public async Task VerifyEmailAsync(VerifyEmailRequest request, CancellationToken ct = default)
    {
        var email = EmailNormalizer.Normalize(request.Email);
        var code = request.Code ?? string.Empty;

        var verified = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByEmailAsync(email, token);
            if (user is null)
            {
                _otp.DummyVerify(code);
                return false;
            }

            if (!await _otp.VerifyAsync(user.UserId, OtpPurpose.EmailVerification, code, _clock.UtcNow, token))
            {
                return false; // commit anyway: the attempt counter must persist
            }

            // Never reactivate a locked/disabled account.
            if (user.Status == UserStatus.PendingVerification)
            {
                user.Status = UserStatus.Active;
                _audit.Record(AuditActions.EmailVerified, user.UserId, true, user.UserId);
            }

            return true;
        }, ct: ct));

        if (!verified)
        {
            throw new ValidationException("The verification code is invalid or has expired.", code: "INVALID_OTP");
        }
    }

    public async Task ResendVerificationAsync(ResendVerificationRequest request, CancellationToken ct = default)
    {
        var email = EmailNormalizer.Normalize(request.Email);

        var issued = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByEmailAsync(email, token);
            if (user is null || user.Status != UserStatus.PendingVerification)
            {
                return ((int UserId, string Code)?)null;
            }

            var now = _clock.UtcNow;
            if (await _otp.IsInCooldownAsync(user.UserId, OtpPurpose.EmailVerification, now, token))
            {
                return null;
            }

            return (user.UserId, await _otp.IssueAsync(user.UserId, OtpPurpose.EmailVerification, now, token));
        }, ct: ct));

        if (issued is { } value)
        {
            _mail.Enqueue(Mails.Verification(email, value.Code));
        }
    }

    // ------------------------------------------------------------------ login

    private enum LoginOutcome
    {
        Success,
        InvalidCredentials,
        LockedOut,
        EmailNotVerified,
        AccountDisabled,
    }

    private sealed record LoginAttempt(LoginOutcome Outcome, LoginResult? Result = null, EmailMessage? Mail = null);

    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var email = EmailNormalizer.Normalize(request.Email);
        var password = request.Password ?? string.Empty;

        // Hash verification is slow and read-only: do it once, outside the (retryable) transaction. Unknown users cost the same.
        var credentials = await _users.GetCredentialsByEmailAsync(email, ct);
        var check = credentials is null
            ? _passwords.VerifyDummy(password)
            : _passwords.Verify(credentials.PasswordHash, password);
        var passwordOk = check != PasswordCheck.Failed;
        var newHash = check == PasswordCheck.SuccessRehashNeeded ? _passwords.Hash(password) : null;

        var attempt = await ConcurrencyRetry.RunAsync(RetryAttempts,
            _ => _tx.ExecuteAsync(token => ApplyLoginAsync(email, passwordOk, credentials?.PasswordHash, newHash, token), ct: ct));

        if (attempt.Mail is not null)
        {
            _mail.Enqueue(attempt.Mail);
        }

        return attempt.Outcome switch
        {
            LoginOutcome.Success => attempt.Result!,
            LoginOutcome.LockedOut => throw new AuthenticationFailedException(
                "The account is temporarily locked. Try again later.", "ACCOUNT_LOCKED_OUT"),
            LoginOutcome.EmailNotVerified => throw new AuthenticationFailedException(
                "The email address has not been verified.", "EMAIL_NOT_VERIFIED"),
            LoginOutcome.AccountDisabled => throw new AuthenticationFailedException(
                "The account is disabled.", "ACCOUNT_DISABLED"),
            _ => throw new AuthenticationFailedException("Invalid credentials.", "INVALID_CREDENTIALS"),
        };
    }

    private async Task<LoginAttempt> ApplyLoginAsync(string email, bool passwordOk, string? verifiedHash, string? newHash, CancellationToken ct)
    {
        var user = await _users.GetByEmailForLoginAsync(email, ct);
        var auth = user?.Authentication;
        if (user is null || auth is null)
        {
            _audit.Record(AuditActions.LoginFailed, null, false);
            return new LoginAttempt(LoginOutcome.InvalidCredentials);
        }

        if (verifiedHash is null || auth.PasswordHash != verifiedHash)
        {
            // The password was changed (or removed) after it was verified: that verification no longer counts.
            _audit.Record(AuditActions.LoginFailed, user.UserId, false, user.UserId);
            return new LoginAttempt(LoginOutcome.InvalidCredentials);
        }

        var now = _clock.UtcNow;

        if (Lockout.IsLocked(auth, now))
        {
            // Locked: refuse even a correct password and do not extend the lock.
            _audit.Record(AuditActions.LoginFailed, user.UserId, false, user.UserId);
            return new LoginAttempt(LoginOutcome.LockedOut);
        }

        if (!passwordOk)
        {
            _audit.Record(AuditActions.LoginFailed, user.UserId, false, user.UserId);
            if (Lockout.RegisterFailure(auth, now))
            {
                _audit.Record(AuditActions.LockedOut, user.UserId, false, user.UserId);
            }

            // The counter is committed by the caller transaction; the error is raised only after that commit.
            return new LoginAttempt(LoginOutcome.InvalidCredentials);
        }

        if (user.Status == UserStatus.PendingVerification)
        {
            _audit.Record(AuditActions.LoginFailed, user.UserId, false, user.UserId);
            return new LoginAttempt(LoginOutcome.EmailNotVerified);
        }

        if (user.Status != UserStatus.Active)
        {
            _audit.Record(AuditActions.LoginFailed, user.UserId, false, user.UserId);
            return new LoginAttempt(LoginOutcome.AccountDisabled);
        }

        if (newHash is not null)
        {
            auth.PasswordHash = newHash;
        }

        var outcome = await _signIn.BeginAsync(user, passwordProven: true, now, ct);
        return new LoginAttempt(LoginOutcome.Success, outcome.Result, outcome.Mail);
    }

    // ------------------------------------------------------------------ second factor

    private enum TwoFactorOutcome
    {
        Success,
        Invalid,
        LockedOut,
    }

    private sealed record TwoFactorAttempt(TwoFactorOutcome Outcome, TokenResponse? Tokens = null);

    public async Task<TokenResponse> VerifyTwoFactorAsync(TwoFactorVerifyRequest request, CancellationToken ct = default)
    {
        var challengeHash = SecretHasher.Sha256Hex(request.ChallengeId ?? string.Empty);
        var code = request.Code ?? string.Empty;

        var attempt = await ConcurrencyRetry.RunAsync(RetryAttempts,
            _ => _tx.ExecuteAsync(token => ApplyTwoFactorAsync(challengeHash, code, token), ct: ct));

        return attempt.Outcome switch
        {
            TwoFactorOutcome.Success => attempt.Tokens!,
            TwoFactorOutcome.LockedOut => throw new AuthenticationFailedException(
                "The account is temporarily locked. Try again later.", "ACCOUNT_LOCKED_OUT"),
            _ => throw new AuthenticationFailedException("The code is invalid or has expired.", "INVALID_TWO_FACTOR_CODE"),
        };
    }

    private async Task<TwoFactorAttempt> ApplyTwoFactorAsync(string challengeHash, string code, CancellationToken ct)
    {
        var challenge = await _challenges.GetByHashAsync(challengeHash, ct);
        if (challenge is null)
        {
            _codes.Dummy(code);
            return new TwoFactorAttempt(TwoFactorOutcome.Invalid);
        }

        var now = _clock.UtcNow;
        if (challenge.ConsumedAt is not null || challenge.ExpiresAt <= now
            || challenge.AttemptCount >= SignInCoordinator.MaxChallengeAttempts)
        {
            return new TwoFactorAttempt(TwoFactorOutcome.Invalid);
        }

        var user = await _users.GetByIdForUpdateAsync(challenge.UserId, ct);
        if (user is null || user.Status != UserStatus.Active || user.SecurityStamp != challenge.SecurityStamp)
        {
            challenge.ConsumedAt = now; // the account changed under the challenge: it can never succeed
            return new TwoFactorAttempt(TwoFactorOutcome.Invalid);
        }

        var factor = await _twoFactors.GetEnabledAsync(user.UserId, ct);
        if (factor is null || factor.Method != challenge.Method)
        {
            challenge.ConsumedAt = now;
            return new TwoFactorAttempt(TwoFactorOutcome.Invalid);
        }

        if (FactorLockout.IsLocked(factor, now))
        {
            // Decided before the code is looked at, so a locked factor reveals nothing about the code.
            return new TwoFactorAttempt(TwoFactorOutcome.LockedOut);
        }

        var kind = await _codes.CheckAsync(user.UserId, factor, code, OtpPurpose.LoginTwoFactor, now, ct);
        if (kind == CodeKind.None)
        {
            // A wrong code counts against the challenge AND the factor, so new challenges give no extra guesses.
            challenge.AttemptCount++;
            _audit.Record(AuditActions.TwoFactorFailed, user.UserId, false, user.UserId);
            if (FactorLockout.RegisterFailure(factor, now))
            {
                _audit.Record(AuditActions.LockedOut, user.UserId, false, user.UserId);
            }

            return new TwoFactorAttempt(TwoFactorOutcome.Invalid);
        }

        // The challenge row carries a concurrency stamp: of two parallel correct requests only one can commit this.
        challenge.ConsumedAt = now;
        FactorLockout.Reset(factor);
        if (kind == CodeKind.Recovery)
        {
            _audit.Record(AuditActions.RecoveryCodeUsed, user.UserId, true, user.UserId);
        }

        return new TwoFactorAttempt(TwoFactorOutcome.Success, _signIn.Complete(user, now));
    }

    public async Task ResendTwoFactorAsync(TwoFactorResendRequest request, CancellationToken ct = default)
    {
        var challengeHash = SecretHasher.Sha256Hex(request.ChallengeId ?? string.Empty);

        var mail = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var challenge = await _challenges.GetByHashAsync(challengeHash, token);
            var now = _clock.UtcNow;
            if (challenge is null || challenge.Method != TwoFactorMethod.Email || challenge.ConsumedAt is not null
                || challenge.ExpiresAt <= now || challenge.AttemptCount >= SignInCoordinator.MaxChallengeAttempts)
            {
                return (EmailMessage?)null;
            }

            var user = await _users.GetByIdForUpdateAsync(challenge.UserId, token);
            if (user is null || user.Status != UserStatus.Active || user.SecurityStamp != challenge.SecurityStamp)
            {
                return null;
            }

            var factor = await _twoFactors.GetEnabledAsync(user.UserId, token);
            if (factor is null || factor.Method != TwoFactorMethod.Email
                || await _otp.IsInCooldownAsync(user.UserId, OtpPurpose.LoginTwoFactor, now, token))
            {
                return null;
            }

            var code = await _otp.IssueAsync(user.UserId, OtpPurpose.LoginTwoFactor, now, token);
            return Mails.TwoFactorLoginCode(user.Email, code);
        }, ct: ct));

        if (mail is not null)
        {
            _mail.Enqueue(mail);
        }
    }

    // ------------------------------------------------------------------ forgot / reset password

    public async Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default)
    {
        var email = EmailNormalizer.Normalize(request.Email);

        var mail = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByEmailAsync(email, token);
            var now = _clock.UtcNow;
            EmailMessage? message = null;
            if (user is { Status: UserStatus.Active }
                && !await _otp.IsInCooldownAsync(user.UserId, OtpPurpose.PasswordReset, now, token))
            {
                message = Mails.PasswordResetCode(email, await _otp.IssueAsync(user.UserId, OtpPurpose.PasswordReset, now, token));
            }
            else
            {
                _otp.DummyVerify(email);
            }

            // Written in every case (known, unknown, inactive, cooling down) so the work done is alike.
            _audit.Record(AuditActions.PasswordResetRequested, user?.UserId, true, user?.UserId);
            return message;
        }, ct: ct));

        if (mail is not null)
        {
            _mail.Enqueue(mail);
        }
    }

    private sealed record ResetAttempt(bool Ok, EmailMessage? Mail);

    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default)
    {
        var email = EmailNormalizer.Normalize(request.Email);
        var code = request.Code ?? string.Empty;
        var errors = PasswordPolicy.Validate(request.NewPassword);
        if (errors.Count > 0)
        {
            throw new ValidationException("One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["newPassword"] = errors.ToArray() });
        }

        // Hashed up front for every request, so valid and invalid requests cost the same.
        var newHash = _passwords.Hash(request.NewPassword);

        var result = await ConcurrencyRetry.RunAsync(RetryAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByEmailForLoginAsync(email, token);
            if (user is null || user.Status != UserStatus.Active)
            {
                _otp.DummyVerify(code);
                return new ResetAttempt(false, null);
            }

            var now = _clock.UtcNow;
            if (!await _otp.VerifyAsync(user.UserId, OtpPurpose.PasswordReset, code, now, token))
            {
                return new ResetAttempt(false, null); // committed anyway: the attempt counter must persist
            }

            if (user.Authentication is { } auth)
            {
                auth.PasswordHash = newHash;
                Lockout.Reset(auth);
            }
            else
            {
                user.Authentication = new Authentication { PasswordHash = newHash }; // a Google-only account gains a password
            }

            user.SecurityStamp = Guid.NewGuid();
            await _sessions.RevokeAllAsync(user.UserId, RefreshTokenRevokedReason.PasswordReset, now, token);
            _audit.Record(AuditActions.PasswordReset, user.UserId, true, user.UserId);
            return new ResetAttempt(true, Mails.PasswordResetNotice(user.Email));
        }, ct: ct));

        if (!result.Ok)
        {
            throw new ValidationException("The code is invalid or has expired.", code: "INVALID_OTP");
        }

        _mail.Enqueue(result.Mail!);
    }

    // ------------------------------------------------------------------ refresh

    private enum RefreshKind
    {
        Success,
        Invalid,
        Reuse,
    }

    private sealed record RefreshAttempt(RefreshKind Kind, TokenResponse? Tokens = null);

    public async Task<TokenResponse> RefreshAsync(RefreshTokenRequest request, CancellationToken ct = default)
    {
        var hash = _tokens.HashRefreshToken(request.RefreshToken ?? string.Empty);
        var raceSuspected = false;
        var sawReuse = false;
        RefreshAttempt? attempt = null;

        for (var i = 0; i < 3 && attempt is null; i++)
        {
            try
            {
                attempt = await _tx.ExecuteAsync(
                    token => RotateAsync(hash, raceSuspected, () => sawReuse = true, token), ct: ct);
            }
            catch (ConflictException ex) when (ConcurrencyRetry.IsConcurrencyConflict(ex))
            {
                // Another request changed the same token first. If it was not a replay, we simply lost the race:
                // on the retry the token looks rotated, which must NOT be treated as reuse.
                raceSuspected = !sawReuse;
            }
        }

        return attempt?.Kind switch
        {
            RefreshKind.Success => attempt.Tokens!,
            RefreshKind.Reuse => throw new AuthenticationFailedException(
                "The refresh token was already used.", "REFRESH_TOKEN_REUSED"),
            _ => throw new AuthenticationFailedException("The refresh token is invalid.", "INVALID_REFRESH_TOKEN"),
        };
    }

    private async Task<RefreshAttempt> RotateAsync(string hash, bool raceSuspected, Action markReuse, CancellationToken ct)
    {
        var old = await _refreshTokens.GetByHashAsync(hash, ct);
        if (old is null)
        {
            return new RefreshAttempt(RefreshKind.Invalid);
        }

        var now = _clock.UtcNow;

        if (old.RevokedAt is not null)
        {
            if (old.RevokedReason != RefreshTokenRevokedReason.Rotated || raceSuspected)
            {
                return new RefreshAttempt(RefreshKind.Invalid);
            }

            // A rotated token is being replayed: assume theft and kill the whole family. Committed before the 401.
            markReuse();
            foreach (var sibling in await _refreshTokens.GetUnrevokedInFamilyAsync(old.FamilyId, ct))
            {
                sibling.RevokedAt = now;
                sibling.RevokedReason = RefreshTokenRevokedReason.ReuseDetected;
            }

            _audit.Record(AuditActions.RefreshTokenReuseDetected, old.UserId, false, old.UserId);
            return new RefreshAttempt(RefreshKind.Reuse);
        }

        if (old.ExpiresAt <= now)
        {
            return new RefreshAttempt(RefreshKind.Invalid);
        }

        var user = await _users.GetByIdWithRolesAsync(old.UserId, ct);
        if (user is null || user.Status != UserStatus.Active)
        {
            return new RefreshAttempt(RefreshKind.Invalid);
        }

        // A token issued under another security stamp (or before stamps were recorded: null) is never honoured.
        if (old.SecurityStamp != user.SecurityStamp)
        {
            return new RefreshAttempt(RefreshKind.Invalid);
        }

        var (tokens, replacement) = _sessions.Issue(user, old.FamilyId, now);
        await _tx.SaveChangesAsync(ct); // insert the replacement first so its id exists for the self-reference

        old.RevokedAt = now;
        old.RevokedReason = RefreshTokenRevokedReason.Rotated;
        old.ReplacedByTokenId = replacement.Id;
        return new RefreshAttempt(RefreshKind.Success, tokens);
    }

    // ------------------------------------------------------------------ logout

    public async Task LogoutAsync(RefreshTokenRequest request, CancellationToken ct = default)
    {
        var callerId = _currentUser.UserId
            ?? throw new AuthenticationFailedException("Authentication is required.", "UNAUTHENTICATED");
        var hash = _tokens.HashRefreshToken(request.RefreshToken ?? string.Empty);

        await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var existing = await _refreshTokens.GetByHashAsync(hash, token);
            if (existing is null || existing.UserId != callerId)
            {
                return false; // unknown or someone else's token: do nothing, reveal nothing
            }

            var now = _clock.UtcNow;
            var family = await _refreshTokens.GetUnrevokedInFamilyAsync(existing.FamilyId, token);
            foreach (var t in family)
            {
                t.RevokedAt = now;
                t.RevokedReason = RefreshTokenRevokedReason.Logout;
            }

            if (family.Count > 0)
            {
                _audit.Record(AuditActions.LoggedOut, callerId, true, callerId);
            }

            return true;
        }, ct: ct));
    }
}
