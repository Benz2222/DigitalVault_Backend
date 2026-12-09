using System.Text.Json.Serialization;
using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.DTOs.Payments;

/// <param name="Price">Price in VND. <c>DurationDays</c> 0 means the plan does not expire (Free).</param>
public sealed record SubscriptionPlanDto(
    int Id,
    string Name,
    int MaxVaults,
    long MaxStorageBytes,
    decimal Price,
    int DurationDays);

/// <param name="VaultCount">Vaults that are not deleted.</param>
/// <param name="StorageUsedBytes">Total size of uploaded documents (deleted documents still count: their encrypted blobs are kept).</param>
public sealed record PlanUsageDto(int VaultCount, long StorageUsedBytes);

/// <summary>The Owner's current plan. <c>StartDate</c>/<c>EndDate</c> are null for the Free plan (it never expires).</summary>
public sealed record MySubscriptionDto(
    int PlanId,
    string PlanName,
    bool IsFree,
    int MaxVaults,
    long MaxStorageBytes,
    DateTime? StartDate,
    DateTime? EndDate,
    PlanUsageDto Usage);

/// <param name="ReturnUrl">Optional: where VNPay sends the browser afterwards; must be one of the allowed return URLs (<c>INVALID_RETURN_URL</c> otherwise). Default: the configured one.</param>
public sealed record CreateVnPayPaymentRequest(int PlanId, string? ReturnUrl = null);

/// <summary>Send the customer's browser to <c>PaymentUrl</c>. The URL is signed and valid until <c>ExpiresAt</c>.</summary>
public sealed record VnPayPaymentDto(long TransactionId, string PaymentUrl, decimal Amount, DateTime ExpiresAt);

/// <param name="Status">Pending, Success or Failed.</param>
/// <param name="Message">Human readable result (English).</param>
public sealed record PaymentResultDto(
    long TransactionId,
    [property: ApiValues(ApiValueSets.PaymentStatuses)]
    string Status,
    string? PlanName,
    decimal Amount,
    DateTime? PaidAt,
    string? ResponseCode,
    string Message);

public sealed record PaymentListItemDto(
    long TransactionId,
    string? PlanName,
    decimal Amount,
    string PaymentMethod,
    [property: ApiValues(ApiValueSets.PaymentStatuses)]
    string Status,
    string? TransactionCode,
    DateTime CreatedAt,
    DateTime? PaidAt,
    string? FailureReason = null,
    string? BankCode = null);

/// <summary>The exact body VNPay expects from the IPN endpoint (property names are PascalCase on purpose).</summary>
public sealed record VnPayIpnResponse(
    [property: JsonPropertyName("RspCode")] string RspCode,
    [property: JsonPropertyName("Message")] string Message);
