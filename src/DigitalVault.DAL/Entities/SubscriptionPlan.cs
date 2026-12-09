using System;
using System.Collections.Generic;

namespace DigitalVault.DAL.Entities;

public partial class SubscriptionPlan : IHasCreatedAt, IHasUpdatedAt
{
    public int PlanId { get; set; }

    public string PlanName { get; set; } = null!;

    public int MaxVaults { get; set; }

    public long MaxStorageBytes { get; set; }

    public decimal Price { get; set; }

    public int DurationDays { get; set; }

    public bool IsActive { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual ICollection<PaymentTransaction> PaymentTransactions { get; set; } = new List<PaymentTransaction>();

    public virtual ICollection<UserSubscription> UserSubscriptions { get; set; } = new List<UserSubscription>();
}
