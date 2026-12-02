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

    /// <summary>Client IP when the token was issued (informational, shown in the session list).</summary>
    public string? CreatedByIp { get; set; }

    /// <summary>Client User-Agent when the token was issued (truncated to 256 characters).</summary>
    public string? UserAgent { get; set; }

    /// <summary>The user's SecurityStamp when the token was issued; refresh refuses a token whose stamp is no longer current. Null (rows from before this column) is refused.</summary>
    public Guid? SecurityStamp { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User User { get; set; } = null!;
}
