using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Interfaces;

namespace DigitalVault.BLL.Security;

/// <summary>TOTP (RFC 6238) on HOTP (RFC 4226), implemented with System.Security.Cryptography only.</summary>
public static class Totp
{
    public const int PeriodSeconds = 30;
    public const int Digits = 6;

    /// <summary>HOTP value for a counter (RFC 4226 section 5.3 dynamic truncation).</summary>
    public static string Hotp(ReadOnlySpan<byte> secret, long counter, int digits = Digits, HashAlgorithmName? algorithm = null)
    {
        Span<byte> message = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(message, counter);

        Span<byte> hash = stackalloc byte[64];
        var written = Hmac(algorithm ?? HashAlgorithmName.SHA1, secret, message, hash);

        var offset = hash[written - 1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        var modulus = (int)Math.Pow(10, digits);
        return (binary % modulus).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
    }

    /// <summary>TOTP value at a Unix time in seconds.</summary>
    public static string Compute(ReadOnlySpan<byte> secret, long unixSeconds, int digits = Digits,
        HashAlgorithmName? algorithm = null, int period = PeriodSeconds)
        => Hotp(secret, unixSeconds / period, digits, algorithm);

    /// <summary>The 30-second time step containing a UTC instant.</summary>
    public static long StepAt(DateTime utc)
        => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds() / PeriodSeconds;

    private static int Hmac(HashAlgorithmName algorithm, ReadOnlySpan<byte> key, ReadOnlySpan<byte> message, Span<byte> destination)
    {
        if (algorithm == HashAlgorithmName.SHA1) return HMACSHA1.HashData(key, message, destination);
        if (algorithm == HashAlgorithmName.SHA256) return HMACSHA256.HashData(key, message, destination);
        if (algorithm == HashAlgorithmName.SHA512) return HMACSHA512.HashData(key, message, destination);
        throw new ArgumentOutOfRangeException(nameof(algorithm));
    }
}

public sealed class TotpService : ITotpService
{
    private const int SecretBytes = 20; // 160 bits, the RFC 4226 recommendation
    private const string Issuer = "DigitalVault";

    public byte[] GenerateSecret() => RandomNumberGenerator.GetBytes(SecretBytes);

    public string ToManualKey(byte[] secret) => Base32.Encode(secret);

    public string BuildOtpauthUri(string accountName, byte[] secret)
    {
        var label = Uri.EscapeDataString($"{Issuer}:{accountName}");
        return $"otpauth://totp/{label}?secret={Base32.Encode(secret)}&issuer={Uri.EscapeDataString(Issuer)}"
               + $"&algorithm=SHA1&digits={Totp.Digits}&period={Totp.PeriodSeconds}";
    }

    public bool TryVerify(byte[] secret, string code, DateTime now, long? lastUsedStep, out long matchedStep)
    {
        matchedStep = 0;
        if (code is not { Length: Totp.Digits } || !code.All(char.IsAsciiDigit))
        {
            return false;
        }

        var current = Totp.StepAt(now);
        var submitted = Encoding.ASCII.GetBytes(code);
        var found = false;
        // All three candidates are always computed and compared so the timing does not reveal which one matched.
        for (var step = current - 1; step <= current + 1; step++)
        {
            var expected = Encoding.ASCII.GetBytes(Totp.Hotp(secret, step));
            var equal = CryptographicOperations.FixedTimeEquals(expected, submitted);
            if (equal && step > (lastUsedStep ?? -1) && !found)
            {
                matchedStep = step;
                found = true;
            }
        }

        return found;
    }
}
