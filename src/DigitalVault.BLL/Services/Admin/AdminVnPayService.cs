using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.Integrations.VnPay;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Admin;

/// <summary>
/// Local self-test of the VNPay settings. It cannot call VNPay, so a present-but-wrong hash secret is not detected here
/// (only a real payment proves it). The hash secret is never part of any result, not even its length or a prefix.
/// </summary>
public sealed class AdminVnPayService : IAdminVnPayService
{
    internal const string Note =
        "This check only validates the settings locally and that signing works. A wrong but present TmnCode or HashSecret "
        + "cannot be detected without a real VNPay call: confirm with a sandbox payment.";

    private readonly IOptions<VnPayOptions> _options;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public AdminVnPayService(
        IOptions<VnPayOptions> options, IAuditService audit, ITransactionManager tx, ICurrentUser currentUser, IClock clock)
    {
        _options = options;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
        _clock = clock;
    }

    public VnPayStatusDto GetStatus()
    {
        var o = _options.Value;
        var missing = Missing(o);
        return new VnPayStatusDto(missing.Count == 0, missing, MaskTmnCode(o.TmnCode), o.BaseUrl, o.ReturnUrl, o.AllowedReturnUrlSet());
    }

    public async Task<VnPayCheckResultDto> CheckAsync(CancellationToken ct = default)
    {
        var actor = _currentUser.RequireUserId();
        var o = _options.Value;
        var checks = new List<VnPayCheckItemDto>
        {
            Present("TmnCode", o.TmnCode),
            Present("HashSecret", o.HashSecret),
            Url("BaseUrl", o.BaseUrl),
            Url("ReturnUrl", o.ReturnUrl),
            SignatureRoundTrip(o),
        };
        var ok = checks.All(c => c.Ok);

        await _tx.ExecuteAsync(token =>
        {
            _audit.Record(AuditActions.AdminVnPayChecked, actor, ok ? AuditResults.Success : AuditResults.Failure, "Integration", null,
                ok ? "ok" : "failed: " + string.Join(", ", checks.Where(c => !c.Ok).Select(c => c.Name)));
            return Task.CompletedTask;
        }, ct: ct);

        return new VnPayCheckResultDto(ok, checks, MaskTmnCode(o.TmnCode), o.BaseUrl, o.ReturnUrl, _clock.UtcNow, Note);
    }

    private static List<string> Missing(VnPayOptions o)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(o.TmnCode))
        {
            missing.Add("TmnCode");
        }

        if (string.IsNullOrWhiteSpace(o.HashSecret))
        {
            missing.Add("HashSecret");
        }

        if (string.IsNullOrWhiteSpace(o.BaseUrl))
        {
            missing.Add("BaseUrl");
        }

        if (string.IsNullOrWhiteSpace(o.ReturnUrl))
        {
            missing.Add("ReturnUrl");
        }

        return missing;
    }

    private static VnPayCheckItemDto Present(string name, string value)
        => string.IsNullOrWhiteSpace(value)
            ? new VnPayCheckItemDto(name, false, $"{name} is not configured.")
            : new VnPayCheckItemDto(name, true, $"{name} is configured.");

    private static VnPayCheckItemDto Url(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new VnPayCheckItemDto(name, false, $"{name} is not configured.");
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? new VnPayCheckItemDto(name, true, $"{name} is a valid URL.")
            : new VnPayCheckItemDto(name, false, $"{name} is not a valid absolute http(s) URL.");
    }

    private static VnPayCheckItemDto SignatureRoundTrip(VnPayOptions o)
    {
        const string name = "SignatureRoundTrip";
        if (string.IsNullOrWhiteSpace(o.HashSecret) || string.IsNullOrWhiteSpace(o.TmnCode))
        {
            return new VnPayCheckItemDto(name, false, "Skipped: TmnCode and HashSecret are both needed to sign.");
        }

        var sample = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["vnp_Amount"] = "1000000",
            ["vnp_Command"] = "pay",
            ["vnp_TmnCode"] = o.TmnCode,
            ["vnp_TxnRef"] = "DVSELFTEST0001",
            ["vnp_OrderInfo"] = "Self test",
        };
        var query = VnPaySigner.BuildQuery(sample, o.HashSecret);
        var parsed = query.Split('&')
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => System.Net.WebUtility.UrlDecode(p[0]), p => System.Net.WebUtility.UrlDecode(p[1]), StringComparer.Ordinal);

        return VnPaySigner.Verify(parsed, o.HashSecret)
            ? new VnPayCheckItemDto(name, true, "A sample request was signed and its signature verified.")
            : new VnPayCheckItemDto(name, false, "Signing a sample request and verifying it failed.");
    }

    /// <summary>First two and last two characters (<c>RS****YA</c>); short codes are fully hidden.</summary>
    internal static string? MaskTmnCode(string tmnCode)
    {
        var value = tmnCode?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return value.Length >= 6 ? $"{value[..2]}****{value[^2..]}" : "****";
    }
}
