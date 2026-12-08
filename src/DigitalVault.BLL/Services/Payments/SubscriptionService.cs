using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Payments;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Payments;

public sealed class SubscriptionService : ISubscriptionService
{
    private readonly ISubscriptionRepository _subscriptions;
    private readonly IDocumentRepository _documents;
    private readonly IPlanLimitService _limits;
    private readonly ICurrentUser _currentUser;

    public SubscriptionService(
        ISubscriptionRepository subscriptions, IDocumentRepository documents, IPlanLimitService limits, ICurrentUser currentUser)
    {
        _subscriptions = subscriptions;
        _documents = documents;
        _limits = limits;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<SubscriptionPlanDto>> ListPlansAsync(CancellationToken ct = default)
    {
        var plans = await _subscriptions.ListActivePlansAsync(ct);
        return plans.Select(p => new SubscriptionPlanDto(p.PlanId, p.PlanName, p.MaxVaults, p.MaxStorageBytes, p.Price, p.DurationDays)).ToList();
    }

    public async Task<MySubscriptionDto> GetMySubscriptionAsync(CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        var plan = await _limits.GetEffectivePlanAsync(userId, ct);
        var vaultCount = await _subscriptions.CountOpenVaultsAsync(userId, ct);
        var storage = await _documents.SumSizeByUploaderAsync(userId, ct);
        return new MySubscriptionDto(plan.PlanId, plan.Name, plan.IsFree, plan.MaxVaults, plan.MaxStorageBytes,
            plan.StartDate, plan.EndDate, new PlanUsageDto(vaultCount, storage));
    }
}
