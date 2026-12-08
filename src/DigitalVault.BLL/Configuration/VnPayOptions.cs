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

    public bool IsConfigured
        => !string.IsNullOrWhiteSpace(TmnCode) && !string.IsNullOrWhiteSpace(HashSecret) && !string.IsNullOrWhiteSpace(BaseUrl);
}
