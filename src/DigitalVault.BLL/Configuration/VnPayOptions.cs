namespace DigitalVault.BLL.Configuration;

/// <summary>
/// VNPay payment gateway settings (section <c>VnPay</c>). <see cref="TmnCode"/> and <see cref="HashSecret"/> are secrets and
/// come from user-secrets / environment variables only. They are optional at startup: when they are empty, creating a payment
/// answers 503 and everything else keeps working.
/// </summary>
public sealed class VnPayOptions
{
    public const string SectionName = "VnPay";

    public string TmnCode { get; set; } = string.Empty;

    public string HashSecret { get; set; } = string.Empty;

    public string BaseUrl { get; set; } = "https://sandbox.vnpayment.vn/paymentv2/vpcpay.html";

    /// <summary>Where VNPay sends the customer's browser afterwards: a page of the frontend, which then calls <c>GET /payments/vnpay/return</c>.</summary>
    public string ReturnUrl { get; set; } = "http://localhost:50808/payment/vnpay-return";

    public string Version { get; set; } = "2.1.0";

    /// <summary>How long the payment link stays valid (VNPay <c>vnp_ExpireDate</c>).</summary>
    public int PaymentTimeoutMinutes { get; set; } = 15;

    /// <summary>
    /// Return URLs a client may ask for in <c>POST /payments/vnpay</c> (section <c>VnPay:AllowedReturnUrls</c>). The configured
    /// <see cref="ReturnUrl"/> is always allowed too. Entries from configuration are added to these defaults.
    /// </summary>
    public List<string> AllowedReturnUrls { get; set; } =
    [
        "http://localhost:50808/payment/vnpay-return",
        "https://digital-vault-psi.vercel.app/payment/vnpay-return",
    ];

    /// <summary>The distinct allowed return URLs: the configured default plus <see cref="AllowedReturnUrls"/>.</summary>
    public IReadOnlyList<string> AllowedReturnUrlSet()
        => new[] { ReturnUrl }.Concat(AllowedReturnUrls)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u.Trim())
            .DistinctBy(NormalizeReturnUrl)
            .ToList();

    /// <summary>Lowercased <c>scheme://host[:port]/path?query</c> without a trailing slash; null when it is not an absolute http(s) URL (or carries a fragment/credentials).</summary>
    public string? NormalizeReturnUrl(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }

        return (uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + uri.Query).ToLowerInvariant();
    }

    /// <summary>Everything needed to create payments (the same items the Admin status reports as missing).</summary>
    public bool IsConfigured => CanVerifySignature && !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(ReturnUrl);

    /// <summary>Enough to verify VNPay callbacks (IPN/return): they only need the secret, not the return URL.</summary>
    public bool CanVerifySignature
        => !string.IsNullOrWhiteSpace(TmnCode) && !string.IsNullOrWhiteSpace(HashSecret) && !string.IsNullOrWhiteSpace(BaseUrl);
}
