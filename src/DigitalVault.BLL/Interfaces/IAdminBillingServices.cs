using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Admin management of plans, payments and subscriptions. Every write is audited in the same transaction.</summary>
public interface IAdminBillingService
{
    Task<IReadOnlyList<AdminPlanDto>> ListPlansAsync(CancellationToken ct = default);

    /// <exception cref="Exceptions.ConflictException"><c>PLAN_NAME_DUPLICATE</c>, <c>FREE_PLAN_ALREADY_EXISTS</c>.</exception>
    Task<AdminPlanDto> CreatePlanAsync(CreateSubscriptionPlanRequest request, CancellationToken ct = default);

    /// <exception cref="Exceptions.BusinessRuleException"><c>FREE_PLAN_PROTECTED</c>.</exception>
    Task<AdminPlanDto> UpdatePlanAsync(int planId, UpdateSubscriptionPlanRequest request, CancellationToken ct = default);

    Task<AdminPlanDto> SetPlanActiveAsync(int planId, bool isActive, CancellationToken ct = default);

    Task<PagedResult<AdminPaymentDto>> ListPaymentsAsync(
        string? status, int? planId, int? userId, string? search, string? transactionCode,
        DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default);

    Task<AdminPaymentDto> GetPaymentAsync(long transactionId, CancellationToken ct = default);

    Task<PagedResult<AdminSubscriptionDto>> ListSubscriptionsAsync(
        int? planId, string? status, string? search, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default);

    Task<AdminOwnerSubscriptionDto> GetOwnerSubscriptionAsync(int userId, CancellationToken ct = default);

    Task<AdminOwnerSubscriptionDto> GrantSubscriptionAsync(int userId, GrantSubscriptionRequest request, CancellationToken ct = default);

    /// <exception cref="Exceptions.BusinessRuleException"><c>SUBSCRIPTION_NOT_ACTIVE</c>.</exception>
    Task<AdminOwnerSubscriptionDto> ExtendSubscriptionAsync(int userId, ExtendSubscriptionRequest request, CancellationToken ct = default);

    /// <exception cref="Exceptions.BusinessRuleException"><c>SUBSCRIPTION_NOT_ACTIVE</c>.</exception>
    Task<AdminOwnerSubscriptionDto> CancelSubscriptionAsync(int userId, CancelSubscriptionRequest request, CancellationToken ct = default);
}

/// <summary>Self-test of the VNPay configuration (no network call, no secret is ever returned).</summary>
public interface IAdminVnPayService
{
    VnPayStatusDto GetStatus();

    Task<VnPayCheckResultDto> CheckAsync(CancellationToken ct = default);
}
