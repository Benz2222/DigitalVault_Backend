using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Payments;

/// <summary>
/// The one rule for putting a user on a paid plan, shared by the VNPay payment and the Admin grant: extending the current
/// subscription of the same plan from its end date, otherwise replacing the current one with a new subscription starting now.
/// </summary>
internal static class SubscriptionActivation
{
    public static async Task<UserSubscription> ApplyAsync(
        ISubscriptionRepository subscriptions,
        int userId,
        int planId,
        int days,
        SubscriptionSource source,
        DateTime now,
        CancellationToken ct)
    {
        var current = await subscriptions.GetCurrentForUpdateAsync(userId, now, ct);
        if (current is not null && current.PlanId == planId)
        {
            current.EndDate = current.EndDate.AddDays(days);
            return current;
        }

        if (current is not null)
        {
            current.Status = UserSubscriptionStatus.Expired; // replaced by the newly bought/granted plan
        }

        var subscription = new UserSubscription
        {
            UserId = userId,
            PlanId = planId,
            StartDate = now,
            EndDate = now.AddDays(days),
            Status = UserSubscriptionStatus.Active,
            Source = source,
        };
        subscriptions.AddSubscription(subscription);
        return subscription;
    }
}
