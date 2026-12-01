using System;
using System.Collections.Generic;

namespace DigitalVault.DAL.Entities;

public partial class Authentication : IHasCreatedAt, IHasUpdatedAt, IHasConcurrencyStamp
{
    public int AuthId { get; set; }

    public int UserId { get; set; }

    public string PasswordHash { get; set; } = null!;

    public int FailedLoginCount { get; set; }

    public DateTime? LockedUntil { get; set; }

    public DateTime? LastLoginAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User User { get; set; } = null!;
}
