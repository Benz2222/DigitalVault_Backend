using DigitalVault.API.Authorization;
using DigitalVault.BLL.DTOs.Payments;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DigitalVault.API.Controllers;

/// <summary>Plans and the Owner's current plan (Free until a paid plan is bought).</summary>
[ApiController]
[Route("api/v1")]
public sealed class SubscriptionsController : ControllerBase
{
    private readonly ISubscriptionService _subscriptions;

    public SubscriptionsController(ISubscriptionService subscriptions)
    {
        _subscriptions = subscriptions;
    }

    /// <summary>Active plans (any signed-in user).</summary>
    [HttpGet("subscription-plans")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<SubscriptionPlanDto>>> Plans(CancellationToken ct)
        => Ok(await _subscriptions.ListPlansAsync(ct));

    /// <summary>The Owner's current plan, its limits and the usage against them.</summary>
    [HttpGet("me/subscription")]
    [Authorize(Policy = Policies.RequireOwner)]
    public async Task<ActionResult<MySubscriptionDto>> Mine(CancellationToken ct)
        => Ok(await _subscriptions.GetMySubscriptionAsync(ct));
}
