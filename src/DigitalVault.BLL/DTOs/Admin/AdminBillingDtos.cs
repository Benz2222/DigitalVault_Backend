using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Payments;

namespace DigitalVault.BLL.DTOs.Admin;

/// <summary>A subscription plan as an Admin sees it (also inactive ones). <c>IsFree</c> means price 0.</summary>
public sealed record AdminPlanDto(
    int Id,
    string Name,
    decimal Price,
    int DurationDays,
    int MaxVaults,
    long MaxStorageBytes,
    bool IsActive,
    bool IsFree,
    int ActiveSubscribers,
    DateTime CreatedAt,
    DateTime UpdatedAt);

/// <param name="Price">VND, 0 or more. A price above 0 makes a paid plan (needs <c>DurationDays</c> above 0); only one plan may be free.</param>
/// <param name="DurationDays">Days a purchase lasts; ignored (stored as 0) for the free plan.</param>
public sealed record CreateSubscriptionPlanRequest(
    string Name,
    decimal Price,
    int DurationDays,
    int MaxVaults,
    long MaxStorageBytes,
    bool IsActive = true);

/// <summary>The free plan may change name and limits but cannot become paid.</summary>
public sealed record UpdateSubscriptionPlanRequest(
    string Name,
    decimal Price,
    int DurationDays,
    int MaxVaults,
    long MaxStorageBytes);

/// <param name="Status">Pending, Success or Failed.</param>
/// <param name="TxnRef">Our reference sent to VNPay (<c>vnp_TxnRef</c>).</param>
/// <param name="ConfirmedBy">Ipn, Return or Admin; null while Pending.</param>
/// <param name="FailureReason">Vietnamese explanation of the VNPay response code; only for Failed payments.</param>
public sealed record AdminPaymentDto(
    long TransactionId,
    int UserId,
    string UserEmail,
    string UserFullName,
    int? PlanId,
    string? PlanName,
    decimal Amount,
    [property: ApiValues(ApiValueSets.PaymentStatuses)]
    string Status,
    string? TxnRef,
    string? VnpTransactionNo,
    string? BankCode,
    string? ResponseCode,
    string? TransactionStatus,
    string? FailureReason,
    string? ConfirmedBy,
    DateTime CreatedAt,
    DateTime? PaidAt);

/// <param name="Status">Effective status: Active (not yet ended), Expired (ended or replaced) or Cancelled (by an Admin).</param>
/// <param name="Source">Payment or AdminGrant.</param>
public sealed record AdminSubscriptionDto(
    int SubscriptionId,
    int UserId,
    string UserEmail,
    string UserFullName,
    int PlanId,
    string PlanName,
    string Status,
    DateTime StartsAt,
    DateTime ExpiresAt,
    DateTime CreatedAt,
    string Source);

/// <summary>An Owner's current effective plan with limits and usage, and all their subscription rows.</summary>
public sealed record AdminOwnerSubscriptionDto(
    int UserId,
    string UserEmail,
    string UserFullName,
    MySubscriptionDto Current,
    IReadOnlyList<AdminSubscriptionDto> History);

/// <param name="DurationDays">Optional, 1..3650; defaults to the plan's duration.</param>
/// <param name="Reason">Required, up to 500 characters; stored in the audit log.</param>
public sealed record GrantSubscriptionRequest(int PlanId, int? DurationDays, string Reason);

/// <param name="Days">1..3650.</param>
public sealed record ExtendSubscriptionRequest(int Days, string Reason);

public sealed record CancelSubscriptionRequest(string Reason);

public sealed record VnPayCheckItemDto(string Name, bool Ok, string Message);

/// <summary>VNPay configuration status. Never contains the hash secret (nor its length or a prefix).</summary>
public sealed record VnPayStatusDto(
    bool Configured,
    IReadOnlyList<string> MissingItems,
    string? TmnCodeMasked,
    string BaseUrl,
    string ReturnUrl,
    IReadOnlyList<string> AllowedReturnUrls);

public sealed record VnPayCheckResultDto(
    bool Ok,
    IReadOnlyList<VnPayCheckItemDto> Checks,
    string? TmnCodeMasked,
    string BaseUrl,
    string ReturnUrl,
    DateTime CheckedAt,
    string Note);
