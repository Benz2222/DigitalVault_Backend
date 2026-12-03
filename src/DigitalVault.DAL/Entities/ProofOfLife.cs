using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class ProofOfLife : IHasCreatedAt, IHasUpdatedAt, IHasConcurrencyStamp
{
    public int CheckId { get; set; }

    public int UserId { get; set; }

    public int FrequencyDays { get; set; }

    public int GracePeriodDays { get; set; }

    public DateTime LastPingAt { get; set; }

    public DateTime NextPingDue { get; set; }

    public ProofOfLifeStatus Status { get; set; }

    public int MissedCount { get; set; }

    public DateTime? LastReminderSentAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User User { get; set; } = null!;
}
