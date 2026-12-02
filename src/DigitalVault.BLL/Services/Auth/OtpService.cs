using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>
/// 6-digit one-time codes stored as HMAC-SHA256 (server key, bound to user and purpose). The plain code exists only in
/// the returned value and in the email. Operations join the caller's transaction and never throw for a wrong code, so
/// the attempt counter is persisted even when the request ends in an error.
/// </summary>
public sealed class OtpService : IOtpService
{
    private readonly IOtpChallengeRepository _challenges;
    private readonly IRandomProvider _random;
    private readonly OtpOptions _options;
    private readonly byte[] _key;

    public OtpService(IOtpChallengeRepository challenges, IRandomProvider random, IOptions<OtpOptions> options)
    {
        _challenges = challenges;
        _random = random;
        _options = options.Value;
        _key = Encoding.UTF8.GetBytes(_options.HashKey);
    }

    public async Task<string> IssueAsync(int userId, OtpPurpose purpose, DateTime now, CancellationToken ct = default)
    {
        foreach (var previous in await _challenges.GetUnconsumedAsync(userId, purpose, ct))
        {
            previous.ConsumedAt = now;
        }

        var code = _random.NextInt(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        _challenges.Add(new OtpChallenge
        {
            UserId = userId,
            Purpose = purpose,
            CodeHash = Hash(userId, purpose, code),
            ExpiresAt = now.AddMinutes(_options.ExpiryMinutes),
            AttemptCount = 0,
        });
        return code;
    }

    public async Task<bool> VerifyAsync(int userId, OtpPurpose purpose, string code, DateTime now, CancellationToken ct = default)
    {
        var challenge = await _challenges.GetLatestUnconsumedAsync(userId, purpose, ct);
        if (challenge is null || challenge.ExpiresAt <= now || challenge.AttemptCount >= _options.MaxAttempts)
        {
            return false;
        }

        if (!FixedTimeEquals(challenge.CodeHash, Hash(userId, purpose, code)))
        {
            challenge.AttemptCount++;
            return false;
        }

        // One success retires every live code of this purpose, not only the one that matched.
        foreach (var live in await _challenges.GetUnconsumedAsync(userId, purpose, ct))
        {
            live.ConsumedAt = now;
        }

        challenge.ConsumedAt = now;
        return true;
    }

    public async Task<bool> IsInCooldownAsync(int userId, OtpPurpose purpose, DateTime now, CancellationToken ct = default)
    {
        var latest = await _challenges.GetLatestAsync(userId, purpose, ct);
        return latest is not null && latest.CreatedAt.AddSeconds(_options.ResendCooldownSeconds) > now;
    }

    public async Task<bool> HasLiveCodeInCooldownAsync(int userId, OtpPurpose purpose, DateTime now, CancellationToken ct = default)
    {
        var live = await _challenges.GetLatestUnconsumedAsync(userId, purpose, ct);
        return live is not null && live.ExpiresAt > now && live.CreatedAt.AddSeconds(_options.ResendCooldownSeconds) > now;
    }

    public void DummyVerify(string code) => _ = Hash(0, OtpPurpose.EmailVerification, code);

    private string Hash(int userId, OtpPurpose purpose, string code)
    {
        var message = Encoding.UTF8.GetBytes($"{userId}:{purpose}:{code}");
        return Convert.ToHexStringLower(HMACSHA256.HashData(_key, message));
    }

    private static bool FixedTimeEquals(string a, string b)
        => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}
