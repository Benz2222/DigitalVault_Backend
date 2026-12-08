using System.Security.Cryptography;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Account;
using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>
/// Turning two-factor authentication on and off for the caller. At most one method is enabled. Enabling and disabling
/// rotate the security stamp and replace every session with one new session (the returned token pair).
/// </summary>
public sealed class TwoFactorService : ITwoFactorService
{
    private const int RetryAttempts = 8;

    private readonly IUserRepository _users;
    private readonly ITwoFactorRepository _twoFactors;
    private readonly IPasswordService _passwords;
    private readonly IOtpService _otp;
    private readonly ITotpService _totp;
    private readonly IEncryptionService _encryption;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _mail;
    private readonly SessionIssuer _sessions;
    private readonly TwoFactorCodeChecker _codes;
    private readonly IClock _clock;
    private readonly ICurrentUser _currentUser;
    private readonly IRuntimePolicyProvider? _policies;

    public TwoFactorService(
        IUserRepository users,
        ITwoFactorRepository twoFactors,
        IPasswordService passwords,
        IOtpService otp,
        ITotpService totp,
        IEncryptionService encryption,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher mail,
        SessionIssuer sessions,
        TwoFactorCodeChecker codes,
        IClock clock,
        ICurrentUser currentUser,
        IRuntimePolicyProvider? policies = null)
    {
        _users = users;
        _twoFactors = twoFactors;
        _passwords = passwords;
        _otp = otp;
        _totp = totp;
        _encryption = encryption;
        _audit = audit;
        _tx = tx;
        _mail = mail;
        _sessions = sessions;
        _codes = codes;
        _clock = clock;
        _currentUser = currentUser;
        _policies = policies;
    }

    private int RequireUserId()
        => _currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.", "UNAUTHENTICATED");

    private static ConflictException AlreadyEnabled()
        => new("Two-factor authentication is already enabled.", "TWO_FACTOR_ALREADY_ENABLED");

    // ------------------------------------------------------------------ status

    public async Task<TwoFactorStatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var all = await _twoFactors.GetAllAsync(userId, ct);
        var enabled = all.FirstOrDefault(t => t.IsEnabled);
        var remaining = enabled is null ? 0 : await _twoFactors.CountUnusedRecoveryCodesAsync(userId, ct);
        var pending = all.Any(t => !t.IsEnabled && t.Method == TwoFactorMethod.Totp);
        return new TwoFactorStatusDto(enabled is not null, enabled?.Method.ToString(), remaining, pending);
    }

    // ------------------------------------------------------------------ TOTP

    private sealed record SetupAttempt(ReauthResult Result, byte[]? Secret, string? Email);

    public async Task<TotpSetupResponse> SetupTotpAsync(TotpSetupRequest? request, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var proof = await Reauth.ProveAsync(_passwords, _users, userId, request?.Password, ct);

        var attempt = await ConcurrencyRetry.RunAsync(RetryAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdForUpdateAsync(userId, token) ?? throw new NotFoundException();
            if (await _twoFactors.GetEnabledAsync(userId, token) is not null)
            {
                throw AlreadyEnabled();
            }

            var now = _clock.UtcNow;
            var gate = Reauth.Apply(user, proof, now, out var lockedNow);
            if (gate != ReauthResult.Ok)
            {
                RecordReauthFailure(userId, gate, lockedNow);
                return new SetupAttempt(gate, null, null);
            }

            var kekVersion = _policies is not null
                ? (int?)(await _policies.GetEncryptionPolicyAsync(token)).ActiveKekVersion
                : null;
            var secret = _totp.GenerateSecret();
            var envelope = _encryption.Encrypt(secret, userId, TwoFactorCodeChecker.TotpSecretPurpose, kekVersion);
            var pending = await _twoFactors.GetAsync(userId, TwoFactorMethod.Totp, token);
            if (pending is null)
            {
                _twoFactors.Add(new TwoFactorAuth { UserId = userId, Method = TwoFactorMethod.Totp, SecretEncrypted = envelope, IsEnabled = false });
            }
            else
            {
                pending.SecretEncrypted = envelope; // a repeated setup replaces the pending secret
                pending.LastUsedTimeStep = null;
            }

            _audit.Record(AuditActions.TwoFactorSetupStarted, userId, true, userId);
            return new SetupAttempt(ReauthResult.Ok, secret, user.Email);
        }, ct: ct));

        AccountService.ThrowIfRejected(attempt.Result, "INVALID_PASSWORD", "The password is incorrect.");
        try
        {
            // The only time the secret leaves the server: shown to the owner to scan or type into the authenticator.
            return new TotpSetupResponse(_totp.BuildOtpauthUri(attempt.Email!, attempt.Secret!), _totp.ToManualKey(attempt.Secret!));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(attempt.Secret);
        }
    }

    private sealed record EnableAttempt(bool CodeOk, IReadOnlyList<string>? RecoveryCodes, TokenResponse? Tokens, EmailMessage? Mail);

    public Task<EnableTwoFactorResponse> EnableTotpAsync(TwoFactorEnableRequest request, CancellationToken ct = default)
        => EnableAsync(request, TwoFactorMethod.Totp, ct);

    public Task<EnableTwoFactorResponse> EnableEmailAsync(TwoFactorEnableRequest request, CancellationToken ct = default)
        => EnableAsync(request, TwoFactorMethod.Email, ct);

    private async Task<EnableTwoFactorResponse> EnableAsync(TwoFactorEnableRequest request, TwoFactorMethod method, CancellationToken ct)
    {
        var userId = RequireUserId();
        var code = (request.Code ?? string.Empty).Trim();

        var attempt = await ConcurrencyRetry.RunAsync(RetryAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdForUpdateAsync(userId, token) ?? throw new NotFoundException();
            var rows = await _twoFactors.GetAllAsync(userId, token);
            if (rows.Any(r => r.IsEnabled))
            {
                throw AlreadyEnabled();
            }

            var now = _clock.UtcNow;
            TwoFactorAuth target;
            if (method == TwoFactorMethod.Totp)
            {
                var pending = rows.FirstOrDefault(r => r.Method == TwoFactorMethod.Totp)
                    ?? throw new ValidationException("Start the authenticator setup first.", code: "TOTP_SETUP_REQUIRED");
                var secret = _codes.TryReadSecret(userId, pending)
                    ?? throw new ValidationException("Start the authenticator setup again.", code: "TOTP_SETUP_REQUIRED");
                long step;
                bool ok;
                try
                {
                    ok = _totp.TryVerify(secret, code, now, null, out step);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(secret);
                }

                if (!ok)
                {
                    return new EnableAttempt(false, null, null, null);
                }

                pending.LastUsedTimeStep = step; // the code that proved possession cannot be replayed at sign-in
                target = pending;
            }
            else
            {
                if (!await _otp.VerifyAsync(userId, OtpPurpose.TwoFactorSetup, code, now, token))
                {
                    return new EnableAttempt(false, null, null, null); // committed anyway: the attempt counter must persist
                }

                target = new TwoFactorAuth { UserId = userId, Method = TwoFactorMethod.Email, IsEnabled = false };
                _twoFactors.Add(target);
            }

            // Leftovers of an abandoned setup (and any old recovery codes) go; the new method is the only one.
            _twoFactors.RemoveRange(rows.Where(r => !ReferenceEquals(r, target)));
            _twoFactors.RemoveRecoveryCodes(await _twoFactors.GetRecoveryCodesAsync(userId, token));
            target.IsEnabled = true;

            var (plain, entities) = _codes.GenerateRecoveryCodes(userId);
            foreach (var entity in entities)
            {
                _twoFactors.AddRecoveryCode(entity);
            }

            user.SecurityStamp = Guid.NewGuid();
            await _sessions.RevokeAllAsync(userId, RefreshTokenRevokedReason.TwoFactorChanged, now, token);
            var (tokens, _) = _sessions.Issue(user, Guid.NewGuid(), now);
            _audit.Record(AuditActions.TwoFactorEnabled, userId, true, userId);
            return new EnableAttempt(true, plain, tokens, Mails.TwoFactorEnabledNotice(user.Email));
        }, ct: ct));

        if (!attempt.CodeOk)
        {
            throw new ValidationException("The code is invalid or has expired.", code: "INVALID_TWO_FACTOR_CODE");
        }

        _mail.Enqueue(attempt.Mail!);
        return new EnableTwoFactorResponse(attempt.RecoveryCodes!, attempt.Tokens!);
    }

    // ------------------------------------------------------------------ email method

    public async Task SetupEmailAsync(CancellationToken ct = default)
    {
        var userId = RequireUserId();

        var mail = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdForUpdateAsync(userId, token) ?? throw new NotFoundException();
            if (await _twoFactors.GetEnabledAsync(userId, token) is not null)
            {
                throw AlreadyEnabled();
            }

            var now = _clock.UtcNow;
            if (await _otp.IsInCooldownAsync(userId, OtpPurpose.TwoFactorSetup, now, token))
            {
                return (EmailMessage?)null;
            }

            _audit.Record(AuditActions.TwoFactorSetupStarted, userId, true, userId);
            return Mails.TwoFactorSetupCode(user.Email, await _otp.IssueAsync(userId, OtpPurpose.TwoFactorSetup, now, token));
        }, ct: ct));

        if (mail is not null)
        {
            _mail.Enqueue(mail);
        }
    }

    public async Task RequestDisableCodeAsync(CancellationToken ct = default)
    {
        var userId = RequireUserId();

        var mail = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdForUpdateAsync(userId, token) ?? throw new NotFoundException();
            var factor = await _twoFactors.GetEnabledAsync(userId, token)
                ?? throw new ConflictException("Two-factor authentication is not enabled.", "TWO_FACTOR_NOT_ENABLED");
            if (factor.Method != TwoFactorMethod.Email)
            {
                throw new ConflictException("The enabled method does not use emailed codes.", "TWO_FACTOR_NOT_EMAIL");
            }

            var now = _clock.UtcNow;
            if (await _otp.IsInCooldownAsync(userId, OtpPurpose.TwoFactorDisable, now, token))
            {
                return (EmailMessage?)null;
            }

            return Mails.TwoFactorDisableCode(user.Email, await _otp.IssueAsync(userId, OtpPurpose.TwoFactorDisable, now, token));
        }, ct: ct));

        if (mail is not null)
        {
            _mail.Enqueue(mail);
        }
    }

    // ------------------------------------------------------------------ disable

    private enum DisableOutcome
    {
        Done,
        BadPassword,
        Locked,
        BadCode,
    }

    private sealed record DisableAttempt(DisableOutcome Outcome, TokenResponse? Tokens = null, EmailMessage? Mail = null);

    public async Task<TokenResponse> DisableAsync(DisableTwoFactorRequest request, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var proof = await Reauth.ProveAsync(_passwords, _users, userId, request.Password, ct);

        var attempt = await ConcurrencyRetry.RunAsync(RetryAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdForUpdateAsync(userId, token) ?? throw new NotFoundException();
            var factor = await _twoFactors.GetEnabledAsync(userId, token)
                ?? throw new ConflictException("Two-factor authentication is not enabled.", "TWO_FACTOR_NOT_ENABLED");
            var now = _clock.UtcNow;

            if (FactorLockout.IsLocked(factor, now))
            {
                return new DisableAttempt(DisableOutcome.Locked);
            }

            var gate = Reauth.Apply(user, proof, now, out var lockedNow);
            if (gate != ReauthResult.Ok)
            {
                RecordReauthFailure(userId, gate, lockedNow);
                return new DisableAttempt(gate == ReauthResult.Locked ? DisableOutcome.Locked : DisableOutcome.BadPassword);
            }

            var kind = await _codes.CheckAsync(userId, factor, request.Code, OtpPurpose.TwoFactorDisable, now, token);
            if (kind == CodeKind.None)
            {
                // A wrong code is a guess like any other: it counts toward the second-factor lockout.
                _audit.Record(AuditActions.TwoFactorFailed, userId, false, userId);
                if (FactorLockout.RegisterFailure(factor, now))
                {
                    _audit.Record(AuditActions.LockedOut, userId, false, userId);
                }

                return new DisableAttempt(DisableOutcome.BadCode);
            }

            if (kind == CodeKind.Recovery)
            {
                _audit.Record(AuditActions.RecoveryCodeUsed, userId, true, userId);
            }

            _twoFactors.RemoveRange(await _twoFactors.GetAllAsync(userId, token));
            _twoFactors.RemoveRecoveryCodes(await _twoFactors.GetRecoveryCodesAsync(userId, token));
            user.SecurityStamp = Guid.NewGuid();
            await _sessions.RevokeAllAsync(userId, RefreshTokenRevokedReason.TwoFactorChanged, now, token);
            var (tokens, _) = _sessions.Issue(user, Guid.NewGuid(), now);
            _audit.Record(AuditActions.TwoFactorDisabled, userId, true, userId);
            return new DisableAttempt(DisableOutcome.Done, tokens, Mails.TwoFactorDisabledNotice(user.Email));
        }, ct: ct));

        switch (attempt.Outcome)
        {
            case DisableOutcome.Locked:
                throw new ForbiddenException("The account is temporarily locked. Try again later.", "ACCOUNT_LOCKED_OUT");
            case DisableOutcome.BadPassword:
                throw new ValidationException("The password is incorrect.", code: "INVALID_PASSWORD");
            case DisableOutcome.BadCode:
                throw new ValidationException("The code is invalid or has expired.", code: "INVALID_TWO_FACTOR_CODE");
        }

        _mail.Enqueue(attempt.Mail!);
        return attempt.Tokens!;
    }

    private void RecordReauthFailure(int userId, ReauthResult gate, bool lockedNow)
    {
        if (gate != ReauthResult.Invalid)
        {
            return;
        }

        _audit.Record(AuditActions.ReauthenticationFailed, userId, false, userId);
        if (lockedNow)
        {
            _audit.Record(AuditActions.LockedOut, userId, false, userId);
        }
    }
}
