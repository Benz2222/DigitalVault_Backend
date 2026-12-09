namespace DigitalVault.BLL.Integrations.VnPay;

/// <summary>Meaning of the VNPay <c>vnp_ResponseCode</c> values, in Vietnamese (shown to Admins as the failure reason).</summary>
public static class VnPayResponseCodes
{
    public const string Success = "00";

    private static readonly Dictionary<string, string> Meanings = new(StringComparer.Ordinal)
    {
        ["00"] = "Giao dịch thành công.",
        ["07"] = "Trừ tiền thành công nhưng giao dịch bị nghi ngờ (gian lận, bất thường).",
        ["09"] = "Thẻ/tài khoản chưa đăng ký dịch vụ Internet Banking tại ngân hàng.",
        ["10"] = "Khách hàng xác thực thông tin thẻ/tài khoản sai quá 3 lần.",
        ["11"] = "Đã hết thời gian chờ thanh toán.",
        ["12"] = "Thẻ/tài khoản của khách hàng bị khóa.",
        ["13"] = "Khách hàng nhập sai mật khẩu xác thực giao dịch (OTP).",
        ["24"] = "Khách hàng đã hủy giao dịch.",
        ["51"] = "Tài khoản không đủ số dư để thực hiện giao dịch.",
        ["65"] = "Tài khoản đã vượt quá hạn mức giao dịch trong ngày.",
        ["75"] = "Ngân hàng thanh toán đang bảo trì.",
        ["79"] = "Khách hàng nhập sai mật khẩu thanh toán quá số lần quy định.",
        ["99"] = "Lỗi khác không xác định từ VNPay.",
    };

    /// <summary>All known codes with their meaning (for documentation and tests).</summary>
    public static IReadOnlyDictionary<string, string> All => Meanings;

    /// <summary>The meaning of the code; a generic text for a missing or unknown code, and for "00" (used only for failed payments, so never "success").</summary>
    public static string Describe(string? responseCode)
        => responseCode is not null && responseCode != Success && Meanings.TryGetValue(responseCode, out var text)
            ? text
            : "Thanh toán không thành công (mã lỗi không xác định).";
}
