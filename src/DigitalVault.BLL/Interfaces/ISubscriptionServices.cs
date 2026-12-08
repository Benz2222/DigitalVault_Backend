using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Payments;

namespace DigitalVault.BLL.Interfaces;

/// <summary>The plan an Owner is on right now. <c>StartDate</c>/<c>EndDate</c> are null for the Free plan.</summary>
public sealed record EffectivePlan(
    int PlanId, string Name, bool IsFree, int MaxVaults, long MaxStorageBytes, DateTime? StartDate, DateTime? EndDate);

/// <summary>Resolves the current plan of a user and enforces its limits. Meant to be called inside the service's transaction.</summary>
public interface IPlanLimitService
{
    /// <summary>Latest Active subscription whose end date is in the future; otherwise the Free plan (expiry is evaluated on read).</summary>
    Task<EffectivePlan> GetEffectivePlanAsync(int userId, CancellationToken ct = default);

    /// <exception cref="Exceptions.BusinessRuleException"><c>PLAN_VAULT_LIMIT_REACHED</c>.</exception>
    Task EnsureCanCreateVaultAsync(int userId, CancellationToken ct = default);

    /// <exception cref="Exceptions.BusinessRuleException"><c>PLAN_STORAGE_LIMIT_REACHED</c>.</exception>
    Task EnsureStorageAvailableAsync(int userId, long additionalBytes, CancellationToken ct = default);
}

/// <summary>Plans and the signed-in Owner's subscription.</summary>
public interface ISubscriptionService
{
    Task<IReadOnlyList<SubscriptionPlanDto>> ListPlansAsync(CancellationToken ct = default);

    Task<MySubscriptionDto> GetMySubscriptionAsync(CancellationToken ct = default);
}

/// <summary>VNPay payments of the signed-in Owner, plus the signed callbacks from VNPay.</summary>
public interface IPaymentService
{
    /// <summary>Creates a Pending payment for the plan and returns the signed VNPay URL.</summary>
    /// <exception cref="Exceptions.ServiceUnavailableException"><c>PAYMENT_NOT_CONFIGURED</c>.</exception>
    /// <exception cref="Exceptions.BusinessRuleException"><c>PLAN_NOT_PURCHASABLE</c> (Free or inactive plan).</exception>
    Task<VnPayPaymentDto> CreateVnPayPaymentAsync(CreateVnPayPaymentRequest request, CancellationToken ct = default);

    /// <summary>VNPay server-to-server notification. Never throws for bad input: the answer carries VNPay's RspCode.</summary>
    Task<VnPayIpnResponse> HandleVnPayIpnAsync(IReadOnlyDictionary<string, string> query, CancellationToken ct = default);

    /// <summary>Verifies the browser return of the signed-in Owner and finalizes the payment idempotently (same path as the IPN).</summary>
    /// <exception cref="Exceptions.ValidationException">Invalid signature or malformed result (400).</exception>
    /// <exception cref="Exceptions.NotFoundException">The payment is not the caller's (404).</exception>
    Task<PaymentResultDto> ConfirmVnPayReturnAsync(IReadOnlyDictionary<string, string> query, CancellationToken ct = default);

    Task<PagedResult<PaymentListItemDto>> ListMyPaymentsAsync(int page, int pageSize, CancellationToken ct = default);
}
