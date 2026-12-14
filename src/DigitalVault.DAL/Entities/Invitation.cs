using System;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

/// <summary>An owner's invitation, sent by email, for a person to take a role on one vault (only Executor is used for now).</summary>
public partial class Invitation : IHasCreatedAt, IHasConcurrencyStamp
{
    public int InvitationId { get; set; }

    public int VaultId { get; set; }

    /// <summary>Normalized (trimmed, lower-case) address of the invited person.</summary>
    public string Email { get; set; } = null!;

    public required InvitationType InvitationType { get; set; }

    /// <summary>SHA-256 hex of the random token that is only sent in the email link.</summary>
    public string TokenHash { get; set; } = null!;

    public InvitationStatus Status { get; set; }

    public int InvitedByUserId { get; set; }

    public int? RespondedByUserId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DateTime? RespondedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual Vault Vault { get; set; } = null!;

    public virtual User InvitedByUser { get; set; } = null!;

    public virtual User? RespondedByUser { get; set; }
}
