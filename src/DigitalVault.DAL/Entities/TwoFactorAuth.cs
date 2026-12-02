using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class TwoFactorAuth : IHasCreatedAt, IHasUpdatedAt, IHasConcurrencyStamp
{
    public int TwoFactorId { get; set; }

    public int UserId { get; set; }

    public TwoFactorMethod Method { get; set; }

    public byte[]? SecretEncrypted { get; set; }

    public long? LastUsedTimeStep { get; set; }

    public bool IsEnabled { get; set; }

    /// <summary>Wrong second-factor codes since the last correct one (any challenge, any account kind).</summary>
    public int FailedCount { get; set; }

    /// <summary>Set after too many wrong codes; the factor refuses every code until it passes.</summary>
    public DateTime? LockedUntil { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User User { get; set; } = null!;
}
