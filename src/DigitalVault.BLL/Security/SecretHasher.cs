using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DigitalVault.BLL.Security;

/// <summary>Hashes for values that must never be stored in clear: opaque ids (SHA-256) and low-entropy codes (keyed HMAC).</summary>
internal static class SecretHasher
{
    /// <summary>SHA-256 hex, for high-entropy random tokens (challenge ids).</summary>
    public static string Sha256Hex(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>HMAC-SHA256 hex under the server key, bound to a domain and a user.</summary>
    public static string Hmac(byte[] key, string domain, int userId, string value)
    {
        var message = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{domain}:{userId}:{value}"));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, message));
    }
}
