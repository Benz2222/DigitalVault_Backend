using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

/// <summary>One-time code issued to a user for a purpose. Only a keyed hash of the code is stored, never the code.</summary>
public partial class OtpChallenge : IHasCreatedAt, IHasConcurrencyStamp
{
    public int OtpChallengeId { get; set; }

    public int UserId { get; set; }

    public OtpPurpose Purpose { get; set; }

    /// <summary>HMAC-SHA256 hex (64 chars) bound to user and purpose; the code itself is never stored.</summary>
    public string CodeHash { get; set; } = null!;

    public DateTime ExpiresAt { get; set; }

    /// <summary>Number of wrong guesses recorded against this challenge.</summary>
    public int AttemptCount { get; set; }

    /// <summary>Set when the code was used or when a newer code replaced it.</summary>
    public DateTime? ConsumedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User User { get; set; } = null!;
}
