using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Auth;

public enum CodeKind
{
    None,
    Totp,
    EmailOtp,
    Recovery,
}

/// <summary>
/// Checks a second-factor code (TOTP, email code or recovery code) inside the caller's transaction. Side effects of a
/// valid code (TOTP step recorded, email code consumed, recovery code used) are applied to tracked entities; a wrong code
/// changes nothing here (the caller counts the failure). Never throws for a wrong code.
/// </summary>
public sealed class TwoFactorCodeChecker
{
    public const string TotpSecretPurpose = "totp-secret";
    public const int RecoveryCodeCount = 10;
    private const string RecoveryDomain = "recovery";
    private const int RecoveryLength = 10;
    private const string RecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // 32 symbols: no I, O, 0, 1

    private readonly ITwoFactorRepository _twoFactors;
    private readonly IOtpService _otp;
    private readonly ITotpService _totp;
    private readonly IEncryptionService _encryption;
    private readonly IRandomProvider _random;
    private readonly byte[] _hashKey;
    private readonly ILogger<TwoFactorCodeChecker> _logger;

    public TwoFactorCodeChecker(
        ITwoFactorRepository twoFactors,
        IOtpService otp,
        ITotpService totp,
        IEncryptionService encryption,
        IRandomProvider random,
        IOptions<OtpOptions> otpOptions,
        ILogger<TwoFactorCodeChecker> logger)
    {
        _twoFactors = twoFactors;
        _otp = otp;
        _totp = totp;
        _encryption = encryption;
        _random = random;
        _hashKey = Encoding.UTF8.GetBytes(otpOptions.Value.HashKey);
        _logger = logger;
    }

    /// <summary>Burns comparable CPU for a challenge that does not exist.</summary>
    public void Dummy(string code) => _ = SecretHasher.Hmac(_hashKey, RecoveryDomain, 0, Normalize(code));

    public async Task<CodeKind> CheckAsync(int userId, TwoFactorAuth factor, string? code, OtpPurpose emailPurpose,
        DateTime now, CancellationToken ct)
    {
        code = (code ?? string.Empty).Trim();
        if (code.Length == Totp.Digits && code.All(char.IsAsciiDigit))
        {
            if (factor.Method == TwoFactorMethod.Totp)
            {
                return TryTotp(userId, factor, code, now) ? CodeKind.Totp : CodeKind.None;
            }

            return await _otp.VerifyAsync(userId, emailPurpose, code, now, ct) ? CodeKind.EmailOtp : CodeKind.None;
        }

        var normalized = Normalize(code);
        var hash = SecretHasher.Hmac(_hashKey, RecoveryDomain, userId, normalized);
        if (normalized.Length != RecoveryLength)
        {
            return CodeKind.None;
        }

        var recovery = await _twoFactors.GetUnusedRecoveryCodeAsync(userId, hash, ct);
        if (recovery is null)
        {
            return CodeKind.None;
        }

        recovery.UsedAt = now;
        return CodeKind.Recovery;
    }

    /// <summary>Decrypts the stored seed; null (fail closed) when it cannot be read.</summary>
    public byte[]? TryReadSecret(int userId, TwoFactorAuth factor)
    {
        if (factor.SecretEncrypted is not { Length: > 0 } envelope)
        {
            return null;
        }

        try
        {
            return _encryption.Decrypt(envelope, userId, TotpSecretPurpose);
        }
        catch (CryptographicException)
        {
            // Wrong/missing key version or tampered data: never say more than this. Recovery codes still work.
            _logger.LogError("A stored TOTP secret of user {UserId} could not be decrypted; two-factor codes fail closed.", userId);
            return null;
        }
    }

    private bool TryTotp(int userId, TwoFactorAuth factor, string code, DateTime now)
    {
        var secret = TryReadSecret(userId, factor);
        if (secret is null)
        {
            return false;
        }

        try
        {
            if (!_totp.TryVerify(secret, code, now, factor.LastUsedTimeStep, out var step))
            {
                return false;
            }

            factor.LastUsedTimeStep = step;
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    /// <summary>New recovery codes: plain text for the user (shown once) and the entities to store (hashes only).</summary>
    public (IReadOnlyList<string> Plain, IReadOnlyList<TwoFactorRecoveryCode> Entities) GenerateRecoveryCodes(int userId)
    {
        var plain = new List<string>(RecoveryCodeCount);
        var entities = new List<TwoFactorRecoveryCode>(RecoveryCodeCount);
        var seen = new HashSet<string>();
        while (plain.Count < RecoveryCodeCount)
        {
            var raw = new string(Enumerable.Range(0, RecoveryLength)
                .Select(_ => RecoveryAlphabet[_random.NextInt(0, RecoveryAlphabet.Length)]).ToArray());
            if (!seen.Add(raw))
            {
                continue;
            }

            plain.Add($"{raw[..5]}-{raw[5..]}");
            entities.Add(new TwoFactorRecoveryCode { UserId = userId, CodeHash = SecretHasher.Hmac(_hashKey, RecoveryDomain, userId, raw) });
        }

        return (plain, entities);
    }

    private static string Normalize(string code)
        => new(code.Where(c => c != '-' && !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant).ToArray());
}
