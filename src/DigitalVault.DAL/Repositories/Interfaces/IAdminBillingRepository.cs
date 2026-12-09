using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

public sealed record AdminPlanRow(
    int PlanId,
    string PlanName,
    decimal Price,
    int DurationDays,
    int MaxVaults,
    long MaxStorageBytes,
    bool IsActive,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    int ActiveSubscribers);

public sealed record AdminPaymentFilter(
    PaymentStatus? Status,
    int? PlanId,
    int? UserId,
    string? Search,
    string? TransactionCode,
    DateTime? FromUtc,
    DateTime? ToUtc);

public sealed record AdminPaymentRow(
    long TransactionId,
    int UserId,
    string UserEmail,
    string UserFullName,
    int? PlanId,
    string? PlanName,
    decimal Amount,
    PaymentStatus Status,
    string? TransactionCode,
    string? ProviderTransactionNo,
    string? BankCode,
    string? ResponseCode,
    string? TransactionStatus,
    PaymentConfirmedBy? ConfirmedBy,
    DateTime CreatedAt,
    DateTime? PaidAt);

public sealed record AdminSubscriptionFilter(
    int? PlanId,
    UserSubscriptionStatus? Status,
    string? Search,
    DateTime? FromUtc,
    DateTime? ToUtc);

/// <summary>A subscription row with its owner and plan; <c>Status</c> is the stored value (the effective status is derived by the caller).</summary>
public sealed record AdminSubscriptionRow(
    int SubscriptionId,
    int UserId,
    string UserEmail,
    string UserFullName,
    int PlanId,
    string PlanName,
    UserSubscriptionStatus Status,
    DateTime StartDate,
    DateTime EndDate,
    DateTime CreatedAt,
    SubscriptionSource Source);

public sealed record AdminBillingUserRow(int UserId, string Email, string FullName, bool IsOwner);

/// <summary>Read-only admin queries over plans, payments and subscriptions (writes go through <see cref="ISubscriptionRepository"/>).</summary>
public interface IAdminBillingRepository
{
    /// <summary>All plans (also inactive) with the number of current subscribers; the free plan counts Owners without a current paid subscription.</summary>
    Task<IReadOnlyList<AdminPlanRow>> ListPlansAsync(DateTime now, CancellationToken ct = default);

    Task<AdminPlanRow?> GetPlanAsync(int planId, DateTime now, CancellationToken ct = default);

    /// <summary>Case-insensitive name check, ignoring <paramref name="excludePlanId"/> when given.</summary>
    Task<bool> PlanNameExistsAsync(string planName, int? excludePlanId, CancellationToken ct = default);

    /// <summary>True when another plan with price 0 exists.</summary>
    Task<bool> FreePlanExistsAsync(int? excludePlanId, CancellationToken ct = default);

    Task<PagedRows<AdminPaymentRow>> ListPaymentsAsync(AdminPaymentFilter filter, int page, int pageSize, CancellationToken ct = default);

    Task<AdminPaymentRow?> GetPaymentAsync(long transactionId, CancellationToken ct = default);

    Task<PagedRows<AdminSubscriptionRow>> ListSubscriptionsAsync(AdminSubscriptionFilter filter, DateTime now, int page, int pageSize, CancellationToken ct = default);

    /// <summary>All subscription rows of the user, newest first.</summary>
    Task<IReadOnlyList<AdminSubscriptionRow>> ListUserSubscriptionsAsync(int userId, CancellationToken ct = default);

    Task<AdminBillingUserRow?> GetUserAsync(int userId, CancellationToken ct = default);
}
