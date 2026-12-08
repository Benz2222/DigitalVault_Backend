using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace DigitalVault.BLL.Integrations.VnPay;

/// <summary>
/// VNPay 2.1.0 request/response signing, exactly as in VNPay's official .NET sample: parameters sorted by key (ordinal),
/// <c>key=UrlEncode(value)</c> joined with <c>&amp;</c> (empty values skipped), HMAC-SHA512 of that string with the hash secret
/// as lowercase hex. The hash itself and <c>vnp_SecureHashType</c> are never part of the signed data.
/// </summary>
public static class VnPaySigner
{
    public const string HashParameter = "vnp_SecureHash";
    public const string HashTypeParameter = "vnp_SecureHashType";

    /// <summary>VNPay works in Vietnam time (UTC+7, no daylight saving); computed from UTC, independent of the server time zone.</summary>
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    /// <summary>The signed query string (<c>a=1&amp;b=2&amp;vnp_SecureHash=...</c>) for a payment request.</summary>
    public static string BuildQuery(IReadOnlyDictionary<string, string> parameters, string hashSecret)
    {
        var data = BuildSignData(parameters);
        return $"{data}&{HashParameter}={ComputeHash(data, hashSecret)}";
    }

    /// <summary>True when the <c>vnp_SecureHash</c> in <paramref name="parameters"/> matches the other <c>vnp_*</c> parameters.</summary>
    public static bool Verify(IReadOnlyDictionary<string, string> parameters, string hashSecret)
    {
        if (!parameters.TryGetValue(HashParameter, out var received) || string.IsNullOrWhiteSpace(received) || string.IsNullOrEmpty(hashSecret))
        {
            return false;
        }

        var expected = ComputeHash(BuildSignData(parameters), hashSecret);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(received.Trim().ToLowerInvariant()));
    }

    /// <summary>Sorted, encoded <c>key=value</c> pairs of the <c>vnp_*</c> parameters (without the hash fields).</summary>
    public static string BuildSignData(IReadOnlyDictionary<string, string> parameters)
        => string.Join('&', parameters
            .Where(p => p.Key.StartsWith("vnp_", StringComparison.Ordinal)
                        && p.Key is not HashParameter and not HashTypeParameter
                        && !string.IsNullOrEmpty(p.Value))
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"{WebUtility.UrlEncode(p.Key)}={WebUtility.UrlEncode(p.Value)}"));

    public static string ComputeHash(string data, string hashSecret)
        => Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(hashSecret), Encoding.UTF8.GetBytes(data)));

    /// <summary>VNPay amounts are the VND amount times 100, as an integer.</summary>
    public static string FormatAmount(decimal amountVnd)
        => decimal.ToInt64(decimal.Round(amountVnd * 100m, 0, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);

    /// <summary>Parses <c>vnp_Amount</c>; null when it is not a non-negative integer.</summary>
    public static long? ParseAmount(string? value)
        => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) ? amount : null;

    /// <summary>UTC instant as <c>yyyyMMddHHmmss</c> in Vietnam time (UTC+7).</summary>
    public static string FormatVietnamTime(DateTime utc)
        => (utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc).Add(VietnamOffset).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
}
