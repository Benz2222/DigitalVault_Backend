using DigitalVault.BLL.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Payments;

/// <summary>
/// Current plan of a user and the Free/Premium limits. Existing data over a limit is never touched or hidden: only creating
/// something new is blocked. The checks are made inside the caller's transaction (a small race between two parallel
/// requests of the same user is accepted).
/// </summary>
public sealed class PlanLimitService : IPlanLimitService
{
    private readonly ISubscriptionRepository _subscriptions;
    private readonly IDocumentRepository _documents;
    private readonly IClock _clock;

    public PlanLimitService(ISubscriptionRepository subscriptions, IDocumentRepository documents, IClock clock)
    {
        _subscriptions = subscriptions;
        _documents = documents;
        _clock = clock;
    }

    public async Task<EffectivePlan> GetEffectivePlanAsync(int userId, CancellationToken ct = default)
    {
        var current = await _subscriptions.GetCurrentAsync(userId, _clock.UtcNow, ct);
        if (current is not null)
        {
            var plan = current.Plan;
            return new EffectivePlan(plan.PlanId, plan.PlanName, plan.Price <= 0, plan.MaxVaults, plan.MaxStorageBytes,
                current.StartDate, current.EndDate);
        }

        var free = await _subscriptions.GetPlanByNameAsync(PlanNames.Free, ct);
        return free is null
            ? new EffectivePlan(0, PlanNames.Free, true, FreePlanDefaults.MaxVaults, FreePlanDefaults.MaxStorageBytes, null, null)
            : new EffectivePlan(free.PlanId, free.PlanName, true, free.MaxVaults, free.MaxStorageBytes, null, null);
    }

    public async Task EnsureCanCreateVaultAsync(int userId, CancellationToken ct = default)
    {
        var plan = await GetEffectivePlanAsync(userId, ct);
        var count = await _subscriptions.CountOpenVaultsAsync(userId, ct);
        if (count >= plan.MaxVaults)
        {
            throw new BusinessRuleException(
                $"Your {plan.Name} plan allows at most {plan.MaxVaults} vault(s). Upgrade your plan to create more.",
                "PLAN_VAULT_LIMIT_REACHED");
        }
    }

    public async Task EnsureStorageAvailableAsync(int userId, long additionalBytes, CancellationToken ct = default)
    {
        var plan = await GetEffectivePlanAsync(userId, ct);
        var used = await _documents.SumSizeByUploaderAsync(userId, ct); // includes Revoked: their blobs are kept
        if (used + additionalBytes > plan.MaxStorageBytes)
        {
            throw new BusinessRuleException(
                $"Your {plan.Name} plan allows {plan.MaxStorageBytes / (1024 * 1024)} MB of document storage. This file would exceed the limit.",
                "PLAN_STORAGE_LIMIT_REACHED");
        }
    }
}
