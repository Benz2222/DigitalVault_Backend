using System.Text.RegularExpressions;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Account;
using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Mapping;
using DigitalVault.BLL.Security;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>Profile, password and session management of the caller (actor = JWT only; every query is scoped to that user).</summary>
public sealed partial class AccountService : IAccountService
{
    private const int RetryAttempts = 8;

    private readonly IUserRepository _users;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly ITwoFactorRepository _twoFactors;
    private readonly IExternalLoginRepository _externalLogins;
    private readonly IPasswordService _passwords;
    private readonly IOtpService _otp;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _mail;
    private readonly SessionIssuer _sessions;
    private readonly IClock _clock;
    private readonly ICurrentUser _currentUser;

    public AccountService(
        IUserRepository users,
        IRefreshTokenRepository refreshTokens,
        ITwoFactorRepository twoFactors,
        IExternalLoginRepository externalLogins,
        IPasswordService passwords,
        IOtpService otp,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher mail,
        SessionIssuer sessions,
        IClock clock,
        ICurrentUser currentUser)
    {
        _users = users;
        _refreshTokens = refreshTokens;
        _twoFactors = twoFactors;
        _externalLogins = externalLogins;
        _passwords = passwords;
        _otp = otp;
        _audit = audit;
        _tx = tx;
        _mail = mail;
        _sessions = sessions;
        _clock = clock;
        _currentUser = currentUser;
    }

    [GeneratedRegex(@"^[0-9+()\-. ]{6,20}$")]
    private static partial Regex PhonePattern();

    private int RequireUserId()
        => _currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.", "UNAUTHENTICATED");

    // ------------------------------------------------------------------ profile

    public async Task<ProfileDto> GetProfileAsync(CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var user = await _users.GetByIdForUpdateAsync(userId, ct) ?? throw new NotFoundException();
        return await BuildProfileAsync(user, ct);
    }

    public async Task<ProfileDto> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var fullName = (request.FullName ?? string.Empty).Trim();
        var phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        var errors = new Dictionary<string, string[]>();
        if (fullName.Length is 0 or > 100) errors["fullName"] = ["Full name is required (max 100 characters)."];
        if (phone is not null && !PhonePattern().IsMatch(phone)) errors["phone"] = ["Phone must be 6-20 characters: digits, spaces and + ( ) - . only."];
        if (errors.Count > 0)
        {
            throw new ValidationException("One or more validation errors occurred.", errors);
        }

        await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdForUpdateAsync(userId, token) ?? throw new NotFoundException();
            user.FullName = fullName;
            user.Phone = phone; // email and roles are never touched here
            _audit.Record(AuditActions.ProfileUpdated, userId, true, userId);
            return true;
        }, ct: ct));

        return await GetProfileAsync(ct);
    }

    private async Task<ProfileDto> BuildProfileAsync(User user, CancellationToken ct)
    {
        var factor = await _twoFactors.GetEnabledAsync(user.UserId, ct);
        var google = await _externalLogins.GetForUserAsync(user.UserId, ExternalLogin.GoogleProvider, ct);
        var dto = user.ToDto();
        return new ProfileDto(dto.Id, dto.FullName, dto.Email, user.Phone, dto.Roles,
            user.Authentication is not null, factor is not null, factor?.Method.ToString(), google is not null);
    }

    // ------------------------------------------------------------------ change password

    private sealed record ChangeAttempt(ReauthResult Result, bool LockedNow, TokenResponse? Tokens, EmailMessage? Mail, bool Unchanged = false);

    public async Task<TokenResponse> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var current = request.CurrentPassword ?? string.Empty;
        var next = request.NewPassword ?? string.Empty;
        var policyErrors = PasswordPolicy.Validate(next);
        if (policyErrors.Count > 0)
        {
            throw new ValidationException("One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["newPassword"] = policyErrors.ToArray() });
        }

        var proof = await Reauth.ProveAsync(_passwords, _users, userId, current, ct);
        if (!proof.HasPassword)
        {
            throw new ConflictException("This account has no password yet. Use the set-password flow.", "PASSWORD_NOT_SET");
        }

        var newHash = _passwords.Hash(next);

        var attempt = await ConcurrencyRetry.RunAsync(RetryAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdForUpdateAsync(userId, token) ?? throw new NotFoundException();
            var now = _clock.UtcNow;
            var gate = Reauth.Apply(user, proof, now, out var lockedNow);
            if (gate != ReauthResult.Ok)
            {
                if (gate == ReauthResult.Invalid)
                {
                    _audit.Record(AuditActions.ReauthenticationFailed, userId, false, userId);
                    if (lockedNow) _audit.Record(AuditActions.LockedOut, userId, false, userId);
                }

                return new ChangeAttempt(gate, lockedNow, null, null);
            }

            if (current == next)
            {
                // Only after the lockout and password checks above, so this answer is never an oracle for the current password.
                return new ChangeAttempt(ReauthResult.Ok, false, null, null, Unchanged: true);
            }

            var auth = user.Authentication!;
            auth.PasswordHash = newHash;
            Lockout.Reset(auth);
            user.SecurityStamp = Guid.NewGuid();
            await _sessions.RevokeAllAsync(userId, RefreshTokenRevokedReason.PasswordChanged, now, token);
            var (tokens, _) = _sessions.Issue(user, Guid.NewGuid(), now);
            _audit.Record(AuditActions.PasswordChanged, userId, true, userId);
            return new ChangeAttempt(ReauthResult.Ok, false, tokens, Mails.PasswordChangedNotice(user.Email));
        }, ct: ct));

        ThrowIfRejected(attempt.Result, "INVALID_PASSWORD", "The current password is incorrect.");
        if (attempt.Unchanged)
        {
            throw new ValidationException("One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["newPassword"] = ["The new password must differ from the current one."] },
                "PASSWORD_UNCHANGED");
        }

        _mail.Enqueue(attempt.Mail!);
        return attempt.Tokens!;
    }

    internal static void ThrowIfRejected(ReauthResult result, string invalidCode, string invalidMessage)
    {
        switch (result)
        {
            case ReauthResult.Locked:
                throw new ForbiddenException("The account is temporarily locked. Try again later.", "ACCOUNT_LOCKED_OUT");
            case ReauthResult.Invalid:
                throw new ValidationException(invalidMessage, code: invalidCode);
        }
    }

    // ------------------------------------------------------------------ set password (accounts without one)

    public async Task RequestSetPasswordCodeAsync(CancellationToken ct = default)
    {
        var userId = RequireUserId();

        var mail = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdForUpdateAsync(userId, token) ?? throw new NotFoundException();
            if (user.Authentication is not null)
            {
                throw new ConflictException("This account already has a password.", "PASSWORD_ALREADY_SET");
            }

            var now = _clock.UtcNow;
            if (await _otp.IsInCooldownAsync(userId, OtpPurpose.SetPassword, now, token))
            {
                return (EmailMessage?)null;
            }

            return Mails.SetPasswordCode(user.Email, await _otp.IssueAsync(userId, OtpPurpose.SetPassword, now, token));
        }, ct: ct));

        if (mail is not null)
        {
            _mail.Enqueue(mail);
        }
    }

    private sealed record SetAttempt(bool Ok, TokenResponse? Tokens, EmailMessage? Mail);

    public async Task<TokenResponse> SetPasswordAsync(SetPasswordRequest request, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var policyErrors = PasswordPolicy.Validate(request.NewPassword);
        if (policyErrors.Count > 0)
        {
            throw new ValidationException("One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["newPassword"] = policyErrors.ToArray() });
        }

        var newHash = _passwords.Hash(request.NewPassword);

        var attempt = await ConcurrencyRetry.RunAsync(RetryAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdForUpdateAsync(userId, token) ?? throw new NotFoundException();
            if (user.Authentication is not null)
            {
                throw new ConflictException("This account already has a password.", "PASSWORD_ALREADY_SET");
            }

            var now = _clock.UtcNow;
            if (!await _otp.VerifyAsync(userId, OtpPurpose.SetPassword, request.Code ?? string.Empty, now, token))
            {
                return new SetAttempt(false, null, null); // committed anyway: the attempt counter must persist
            }

            user.Authentication = new Authentication { PasswordHash = newHash };
            user.SecurityStamp = Guid.NewGuid();
            await _sessions.RevokeAllAsync(userId, RefreshTokenRevokedReason.PasswordChanged, now, token);
            var (tokens, _) = _sessions.Issue(user, Guid.NewGuid(), now);
            _audit.Record(AuditActions.PasswordSet, userId, true, userId);
            return new SetAttempt(true, tokens, Mails.PasswordChangedNotice(user.Email));
        }, ct: ct));

        if (!attempt.Ok)
        {
            throw new ValidationException("The code is invalid or has expired.", code: "INVALID_OTP");
        }

        _mail.Enqueue(attempt.Mail!);
        return attempt.Tokens!;
    }

    // ------------------------------------------------------------------ sessions

    public async Task<IReadOnlyList<SessionDto>> GetSessionsAsync(CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var current = _currentUser.SessionId;
        var sessions = await _refreshTokens.GetActiveSessionsAsync(userId, _clock.UtcNow, ct);
        return sessions
            .Select(s => new SessionDto(s.FamilyId, s.Ip, s.UserAgent, s.CreatedAt, s.LastUsedAt, s.ExpiresAt, s.FamilyId == current))
            .ToList();
    }

    public async Task RevokeSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var userId = RequireUserId();

        var revoked = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            // Scoped by the caller: another user's session id behaves exactly like an unknown one.
            var tokens = await _refreshTokens.GetUnrevokedInFamilyForUserAsync(sessionId, userId, token);
            if (tokens.Count == 0)
            {
                return false;
            }

            var now = _clock.UtcNow;
            foreach (var t in tokens)
            {
                t.RevokedAt = now;
                t.RevokedReason = RefreshTokenRevokedReason.SessionRevoked;
            }

            _audit.Record(AuditActions.SessionRevoked, userId, true, userId);
            return true;
        }, ct: ct));

        if (!revoked)
        {
            throw new NotFoundException("The session was not found.");
        }
    }
}
