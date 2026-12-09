using DigitalVault.API.Authorization;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DigitalVault.API.Controllers;

/// <summary>Admin management of subscription plans, payments, owners' subscriptions and the VNPay configuration check.</summary>
[ApiController]
[Route("api/v1/admin")]
[Authorize(Policy = Policies.RequireAdmin)]
public sealed class AdminBillingController : ControllerBase
{
    private readonly IAdminBillingService _billing;
    private readonly IAdminVnPayService _vnPay;

    public AdminBillingController(IAdminBillingService billing, IAdminVnPayService vnPay)
    {
        _billing = billing;
        _vnPay = vnPay;
    }

    // ---- VNPay configuration

    /// <summary>Configuration status (TmnCode masked, never the hash secret).</summary>
    [HttpGet("integrations/vnpay")]
    public ActionResult<VnPayStatusDto> GetVnPayStatus() => Ok(_vnPay.GetStatus());

    /// <summary>Local self-test: required settings present and a sample request signs and verifies.</summary>
    [HttpPost("integrations/vnpay/check")]
    public async Task<ActionResult<VnPayCheckResultDto>> CheckVnPay(CancellationToken ct)
        => Ok(await _vnPay.CheckAsync(ct));

    // ---- Plans

    [HttpGet("subscription-plans")]
    public async Task<ActionResult<IReadOnlyList<AdminPlanDto>>> ListPlans(CancellationToken ct)
        => Ok(await _billing.ListPlansAsync(ct));

    [HttpPost("subscription-plans")]
    public async Task<ActionResult<AdminPlanDto>> CreatePlan(CreateSubscriptionPlanRequest request, CancellationToken ct)
    {
        var plan = await _billing.CreatePlanAsync(request, ct);
        return Created($"/api/v1/admin/subscription-plans/{plan.Id}", plan);
    }

    [HttpPut("subscription-plans/{id:int}")]
    public async Task<ActionResult<AdminPlanDto>> UpdatePlan(int id, UpdateSubscriptionPlanRequest request, CancellationToken ct)
        => Ok(await _billing.UpdatePlanAsync(id, request, ct));

    [HttpPost("subscription-plans/{id:int}/activate")]
    public async Task<ActionResult<AdminPlanDto>> ActivatePlan(int id, CancellationToken ct)
        => Ok(await _billing.SetPlanActiveAsync(id, true, ct));

    [HttpPost("subscription-plans/{id:int}/deactivate")]
    public async Task<ActionResult<AdminPlanDto>> DeactivatePlan(int id, CancellationToken ct)
        => Ok(await _billing.SetPlanActiveAsync(id, false, ct));

    // ---- Payments

    [HttpGet("payments")]
    public async Task<ActionResult<PagedResult<AdminPaymentDto>>> ListPayments(
        [FromQuery] AdminPaymentFilterQuery query, CancellationToken ct)
        => Ok(await _billing.ListPaymentsAsync(
            query.Status, query.PlanId, query.UserId, query.Search, query.TransactionCode, query.From, query.To, query.Page, query.PageSize, ct));

    [HttpGet("payments/{id:long}")]
    public async Task<ActionResult<AdminPaymentDto>> GetPayment(long id, CancellationToken ct)
        => Ok(await _billing.GetPaymentAsync(id, ct));

    // ---- Subscriptions

    [HttpGet("subscriptions")]
    public async Task<ActionResult<PagedResult<AdminSubscriptionDto>>> ListSubscriptions(
        [FromQuery] AdminSubscriptionFilterQuery query, CancellationToken ct)
        => Ok(await _billing.ListSubscriptionsAsync(query.PlanId, query.Status, query.Search, query.From, query.To, query.Page, query.PageSize, ct));

    [HttpGet("subscriptions/{userId:int}")]
    public async Task<ActionResult<AdminOwnerSubscriptionDto>> GetOwnerSubscription(int userId, CancellationToken ct)
        => Ok(await _billing.GetOwnerSubscriptionAsync(userId, ct));

    [HttpPost("subscriptions/{userId:int}/grant")]
    public async Task<ActionResult<AdminOwnerSubscriptionDto>> Grant(int userId, GrantSubscriptionRequest request, CancellationToken ct)
        => Ok(await _billing.GrantSubscriptionAsync(userId, request, ct));

    [HttpPost("subscriptions/{userId:int}/extend")]
    public async Task<ActionResult<AdminOwnerSubscriptionDto>> Extend(int userId, ExtendSubscriptionRequest request, CancellationToken ct)
        => Ok(await _billing.ExtendSubscriptionAsync(userId, request, ct));

    [HttpPost("subscriptions/{userId:int}/cancel")]
    public async Task<ActionResult<AdminOwnerSubscriptionDto>> Cancel(int userId, CancelSubscriptionRequest request, CancellationToken ct)
        => Ok(await _billing.CancelSubscriptionAsync(userId, request, ct));
}
