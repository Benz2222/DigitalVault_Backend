using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Payments;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Integrations.VnPay;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Payments;

/// <summary>
/// VNPay payments. The IPN and the browser return share one idempotent finalize path: a Pending payment is moved to
/// Success/Failed exactly once, the subscription is created or extended and an audit entry is written in the same transaction.
/// The signature is the only authentication of the IPN; the return additionally requires the payment to belong to the caller.
/// </summary>
public sealed class PaymentService : IPaymentService
{
    private const int MaxAttempts = 3;

    private readonly ISubscriptionRepository _subscriptions;
    private readonly IOptions<VnPayOptions> _options;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly ILogger<PaymentService> _logger;

    public PaymentService(
        ISubscriptionRepository subscriptions,
        IOptions<VnPayOptions> options,
        IAuditService audit,
        ITransactionManager tx,
        ICurrentUser currentUser,
        IClock clock,
        ILogger<PaymentService> logger)
    {
        _subscriptions = subscriptions;
        _options = options;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
        _clock = clock;
        _logger = logger;
    }

    public async Task<VnPayPaymentDto> CreateVnPayPaymentAsync(CreateVnPayPaymentRequest request, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        var options = RequireConfigured();
        var returnUrl = ResolveReturnUrl(request.ReturnUrl, options);

        var plan = await _subscriptions.GetPlanByIdAsync(request.PlanId, ct) ?? throw new NotFoundException("The plan was not found.");
        if (!plan.IsActive || plan.Price <= 0 || plan.DurationDays <= 0)
        {
            throw new BusinessRuleException("This plan cannot be purchased.", "PLAN_NOT_PURCHASABLE");
        }

        var now = _clock.UtcNow;
        var expiresAt = now.AddMinutes(Math.Clamp(options.PaymentTimeoutMinutes, 1, 1440));
        var code = $"DV{VnPaySigner.FormatVietnamTime(now)}{RandomNumberGenerator.GetHexString(12)}"; // unique vnp_TxnRef

        var transactionId = await _tx.ExecuteAsync(async token =>
        {
            var payment = new PaymentTransaction
            {
                UserId = userId,
                PlanId = plan.PlanId,
                Amount = plan.Price,
                PaymentMethod = PaymentMethods.VnPay,
                TransactionCode = code,
                Status = PaymentStatus.Pending,
                ExpiresAt = expiresAt,
            };
            _subscriptions.AddPayment(payment);
            await _tx.SaveChangesAsync(token); // identity key needed for the audit entry
            _audit.Record(AuditActions.PaymentCreated, userId, true, (int)payment.TransactionId, nameof(PaymentTransaction));
            return payment.TransactionId;
        }, ct: ct);

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["vnp_Version"] = options.Version,
            ["vnp_Command"] = "pay",
            ["vnp_TmnCode"] = options.TmnCode,
            ["vnp_Amount"] = VnPaySigner.FormatAmount(plan.Price),
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = code,
            ["vnp_OrderInfo"] = ToAscii($"Thanh toan goi {plan.PlanName} {plan.DurationDays} ngay"),
            ["vnp_OrderType"] = "other",
            ["vnp_Locale"] = "vn",
            ["vnp_ReturnUrl"] = returnUrl,
            ["vnp_IpAddr"] = _currentUser.IpAddress ?? "127.0.0.1",
            ["vnp_CreateDate"] = VnPaySigner.FormatVietnamTime(now),
            ["vnp_ExpireDate"] = VnPaySigner.FormatVietnamTime(expiresAt),
        };
        var url = $"{options.BaseUrl}?{VnPaySigner.BuildQuery(parameters, options.HashSecret)}";
        return new VnPayPaymentDto(transactionId, url, plan.Price, expiresAt);
    }

    public async Task<VnPayIpnResponse> HandleVnPayIpnAsync(IReadOnlyDictionary<string, string> query, CancellationToken ct = default)
    {
        var options = _options.Value;
        if (!options.CanVerifySignature || !VnPaySigner.Verify(query, options.HashSecret))
        {
            _logger.LogWarning("VNPay IPN rejected: invalid signature.");
            return new VnPayIpnResponse("97", "Invalid signature");
        }

        try
        {
            var result = await FinalizeAsync(query, requiredUserId: null, ct);
            return result.Outcome switch
            {
                FinalizeOutcome.NotFound => new VnPayIpnResponse("01", "Order not found"),
                FinalizeOutcome.InvalidAmount => new VnPayIpnResponse("04", "Invalid amount"),
                FinalizeOutcome.AlreadyFinalized => new VnPayIpnResponse("02", "Order already confirmed"),
                _ => new VnPayIpnResponse("00", "Confirm Success"),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No payload, hash or message is logged: only the type (VNPay retries the IPN on 99).
            _logger.LogError("VNPay IPN failed with {ExceptionType}.", ex.GetType().FullName);
            return new VnPayIpnResponse("99", "Unknown error");
        }
    }

    public async Task<PaymentResultDto> ConfirmVnPayReturnAsync(IReadOnlyDictionary<string, string> query, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        var options = RequireConfigured();

        if (!VnPaySigner.Verify(query, options.HashSecret))
        {
            throw new ValidationException("The payment result could not be verified.",
                new Dictionary<string, string[]> { ["vnp_SecureHash"] = ["The signature is invalid."] }, "INVALID_PAYMENT_SIGNATURE");
        }

        var result = await FinalizeAsync(query, userId, ct);
        return result.Outcome switch
        {
            FinalizeOutcome.NotFound => throw new NotFoundException("The payment was not found."),
            FinalizeOutcome.InvalidAmount => throw new ValidationException("The paid amount does not match the order.",
                new Dictionary<string, string[]> { ["vnp_Amount"] = ["The amount does not match the order."] }, "INVALID_PAYMENT_AMOUNT"),
            _ => result.Payment!,
        };
    }

    public async Task<PagedResult<PaymentListItemDto>> ListMyPaymentsAsync(int page, int pageSize, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        PagingRules.Validate(page, pageSize);
        var rows = await _subscriptions.GetPaymentPageAsync(userId, page, pageSize, ct);
        var items = rows.Items
            .Select(r => new PaymentListItemDto(
                r.TransactionId, r.PlanName, r.Amount, r.PaymentMethod, r.Status, r.TransactionCode, r.CreatedAt, r.PaidAt,
                r.Status == nameof(PaymentStatus.Failed) ? VnPayResponseCodes.Describe(r.ResponseCode) : null, r.BankCode))
            .ToList();
        return new PagedResult<PaymentListItemDto>(items, page, pageSize, rows.TotalCount);
    }

    private enum FinalizeOutcome
    {
        NotFound,
        InvalidAmount,
        AlreadyFinalized,
        Applied,
    }

    private sealed record FinalizeResult(FinalizeOutcome Outcome, PaymentResultDto? Payment);

    /// <summary>
    /// Loads the payment by our reference (scoped to the user for the return), checks the amount and applies the provider result
    /// once. Safe to run twice and concurrently: the loser of a race hits the concurrency stamp, re-runs and sees the final state.
    /// </summary>
    private Task<FinalizeResult> FinalizeAsync(IReadOnlyDictionary<string, string> query, int? requiredUserId, CancellationToken ct)
        => ConcurrencyRetry.RunAsync(MaxAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var code = query.GetValueOrDefault("vnp_TxnRef") ?? string.Empty;
            var payment = requiredUserId is { } userId
                ? await _subscriptions.GetOwnedPaymentByCodeForUpdateAsync(userId, PaymentMethods.VnPay, code, token)
                : await _subscriptions.GetPaymentByCodeForUpdateAsync(PaymentMethods.VnPay, code, token);
            if (payment is null)
            {
                return new FinalizeResult(FinalizeOutcome.NotFound, null);
            }

            if (VnPaySigner.ParseAmount(query.GetValueOrDefault("vnp_Amount")) != VnPaySigner.ParseAmount(VnPaySigner.FormatAmount(payment.Amount)))
            {
                return new FinalizeResult(FinalizeOutcome.InvalidAmount, null);
            }

            if (payment.Status != PaymentStatus.Pending)
            {
                return new FinalizeResult(FinalizeOutcome.AlreadyFinalized, ToResult(payment));
            }

            var responseCode = query.GetValueOrDefault("vnp_ResponseCode");
            var success = responseCode == "00" && query.GetValueOrDefault("vnp_TransactionStatus") == "00";
            var now = _clock.UtcNow;
            payment.ProviderTransactionNo = TextUtil.TruncateOrNull(query.GetValueOrDefault("vnp_TransactionNo"), 50);
            payment.ProviderResponseCode = TextUtil.TruncateOrNull(responseCode, 10);
            payment.ProviderTransactionStatus = TextUtil.TruncateOrNull(query.GetValueOrDefault("vnp_TransactionStatus"), 10);
            payment.BankCode = TextUtil.TruncateOrNull(query.GetValueOrDefault("vnp_BankCode"), 20);
            payment.ConfirmedBy = requiredUserId is null ? PaymentConfirmedBy.Ipn : PaymentConfirmedBy.Return;

            if (success)
            {
                await ActivateSubscriptionAsync(payment, now, token);
                payment.Status = PaymentStatus.Success;
                payment.PaidAt = now;
                _audit.Record(AuditActions.PaymentSucceeded, payment.UserId, true, (int)payment.TransactionId, nameof(PaymentTransaction));
            }
            else
            {
                payment.Status = PaymentStatus.Failed;
                _audit.Record(AuditActions.PaymentFailed, payment.UserId, false, (int)payment.TransactionId, nameof(PaymentTransaction));
            }

            return new FinalizeResult(FinalizeOutcome.Applied, ToResult(payment));
        }, ct: ct));

    /// <summary>Extends the current subscription of the same plan from its end date, otherwise starts a new one now.</summary>
    private async Task ActivateSubscriptionAsync(PaymentTransaction payment, DateTime now, CancellationToken ct)
    {
        var plan = payment.Plan ?? throw new DataStoreException();
        var subscription = await SubscriptionActivation.ApplyAsync(
            _subscriptions, payment.UserId, plan.PlanId, plan.DurationDays, SubscriptionSource.Payment, now, ct);
        if (subscription.SubscriptionId > 0)
        {
            payment.SubscriptionId = subscription.SubscriptionId; // extended an existing one
        }
        else
        {
            payment.Subscription = subscription;
        }
    }

    private static PaymentResultDto ToResult(PaymentTransaction payment)
        => new(payment.TransactionId, payment.Status.ToString(), payment.Plan?.PlanName, payment.Amount, payment.PaidAt,
            payment.ProviderResponseCode, Describe(payment.Status, payment.ProviderResponseCode));

    private static string Describe(PaymentStatus status, string? responseCode) => status switch
    {
        PaymentStatus.Success => "Payment successful.",
        PaymentStatus.Pending => "Payment is waiting for confirmation.",
        _ => responseCode switch
        {
            "07" => "The payment was suspected of fraud and was declined.",
            "09" => "The card or account has not registered Internet Banking.",
            "10" => "Card or account information was entered incorrectly too many times.",
            "11" => "The payment time ran out.",
            "12" => "The card or account is locked.",
            "13" => "The one-time password was entered incorrectly.",
            "24" => "The payment was cancelled.",
            "51" => "The account balance is not enough.",
            "65" => "The account has reached its daily transaction limit.",
            "75" => "The bank is under maintenance.",
            "79" => "The payment password was entered incorrectly too many times.",
            _ => "The payment failed.",
        },
    };

    /// <summary>The default return URL when none is given; otherwise the URL must be on the allowlist (compared normalized, case-insensitive).</summary>
    private static string ResolveReturnUrl(string? requested, VnPayOptions options)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            return options.ReturnUrl;
        }

        var wanted = options.NormalizeReturnUrl(requested);
        var match = wanted is null ? null : options.AllowedReturnUrlSet().FirstOrDefault(u => options.NormalizeReturnUrl(u) == wanted);
        return match ?? throw new ValidationException("The return URL is not allowed.",
            new Dictionary<string, string[]> { ["returnUrl"] = ["The return URL is not on the allowed list."] }, "INVALID_RETURN_URL");
    }

    private VnPayOptions RequireConfigured()
    {
        var options = _options.Value;
        return options.IsConfigured
            ? options
            : throw new ServiceUnavailableException("Online payment is not configured.", "PAYMENT_NOT_CONFIGURED");
    }

    /// <summary>VNPay wants an ASCII order description: accents are removed and anything else non-ASCII becomes a space.</summary>
    internal static string ToAscii(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value.Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            sb.Append(c is >= ' ' and <= '~' ? c : ' ');
        }

        return TextUtil.Truncate(sb.ToString().Trim(), 255);
    }
}
