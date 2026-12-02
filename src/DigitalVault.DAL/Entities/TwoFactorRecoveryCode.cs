namespace DigitalVault.DAL.Entities;

/// <summary>Single-use recovery code. Only a keyed HMAC of the code is stored.</summary>
public partial class TwoFactorRecoveryCode : IHasCreatedAt, IHasConcurrencyStamp
{
    public int TwoFactorRecoveryCodeId { get; set; }

    public int UserId { get; set; }

    /// <summary>HMAC-SHA256 hex (64 chars) bound to the user.</summary>
    public string CodeHash { get; set; } = null!;

    public DateTime? UsedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User User { get; set; } = null!;
}
