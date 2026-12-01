using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class RefreshToken : IHasCreatedAt, IHasConcurrencyStamp
{
    public int Id { get; set; }

    public int UserId { get; set; }

    /// <summary>SHA-256 hex (64 chars) of the opaque token; the raw token is never stored.</summary>
    public string TokenHash { get; set; } = null!;

    public Guid FamilyId { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    public RefreshTokenRevokedReason? RevokedReason { get; set; }

    public int? ReplacedByTokenId { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User User { get; set; } = null!;
}
