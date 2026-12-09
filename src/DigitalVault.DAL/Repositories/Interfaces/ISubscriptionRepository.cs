using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Read-only payment row for the history list (no entity is attached to the change tracker).</summary>
public sealed record PaymentRow(
    long TransactionId,
    string? PlanName,
    decimal Amount,
    string PaymentMethod,
    string? TransactionCode,
    string Status,
    DateTime CreatedAt,
    DateTime? PaidAt,
    string? BankCode = null,
    string? ResponseCode = null);

/// <summary>
/// Plans, subscriptions and payment transactions. Every query that loads something for a user takes the user id, so another
/// user's subscription or payment is simply not found.
/// </summary>
public interface ISubscriptionRepository
{
    Task<IReadOnlyList<SubscriptionPlan>> ListActivePlansAsync(CancellationToken ct = default);

    Task<SubscriptionPlan?> GetPlanByIdAsync(int planId, CancellationToken ct = default);

    Task<SubscriptionPlan?> GetPlanByNameAsync(string planName, CancellationToken ct = default);

    /// <summary>The free plan (price 0), by price and not by name so an Admin may rename it; untracked.</summary>
    Task<SubscriptionPlan?> GetFreePlanAsync(CancellationToken ct = default);

    /// <summary>Tracked plan for editing, or null.</summary>
    Task<SubscriptionPlan?> GetPlanForUpdateAsync(int planId, CancellationToken ct = default);

    void AddPlan(SubscriptionPlan plan);

    /// <summary>Tracked Active, not yet ended subscriptions of the user whose plan is paid (price above 0), latest end first.</summary>
    Task<IReadOnlyList<UserSubscription>> ListCurrentPaidForUpdateAsync(int userId, DateTime now, CancellationToken ct = default);

    /// <summary>The user's Active subscription whose end date is after <paramref name="now"/> (latest end first), with its plan; untracked.</summary>
    Task<UserSubscription?> GetCurrentAsync(int userId, DateTime now, CancellationToken ct = default);

    /// <summary>Same as <see cref="GetCurrentAsync"/> but tracked, for extending/replacing it.</summary>
    Task<UserSubscription?> GetCurrentForUpdateAsync(int userId, DateTime now, CancellationToken ct = default);

    /// <summary>Number of the user's vaults that are not Closed (a deleted vault is Closed).</summary>
    Task<int> CountOpenVaultsAsync(int userId, CancellationToken ct = default);

    /// <summary>Tracked payment with its plan, found by the provider reference (used by the signed provider callback), or null.</summary>
    Task<PaymentTransaction?> GetPaymentByCodeForUpdateAsync(string paymentMethod, string transactionCode, CancellationToken ct = default);

    /// <summary>Tracked payment with its plan of that user only, or null.</summary>
    Task<PaymentTransaction?> GetOwnedPaymentByCodeForUpdateAsync(int userId, string paymentMethod, string transactionCode, CancellationToken ct = default);

    Task<PagedRows<PaymentRow>> GetPaymentPageAsync(int userId, int page, int pageSize, CancellationToken ct = default);

    void AddPayment(PaymentTransaction payment);

    void AddSubscription(UserSubscription subscription);
}
