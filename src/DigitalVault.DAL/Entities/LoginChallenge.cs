using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

/// <summary>
/// Pending second step of a sign-in. The client holds an opaque random challenge id; only its SHA-256 is stored.
/// Bound to the user's security stamp at issue time: if the stamp changes the challenge is dead.
/// </summary>
public partial class LoginChallenge : IHasCreatedAt, IHasConcurrencyStamp
{
    public int LoginChallengeId { get; set; }

    public int UserId { get; set; }

    /// <summary>SHA-256 hex (64 chars) of the opaque challenge id.</summary>
    public string ChallengeHash { get; set; } = null!;

    public TwoFactorMethod Method { get; set; }

    public DateTime ExpiresAt { get; set; }

    /// <summary>Wrong codes recorded against this challenge.</summary>
    public int AttemptCount { get; set; }

    public DateTime? ConsumedAt { get; set; }

    /// <summary>The user's SecurityStamp when the challenge was issued.</summary>
    public Guid SecurityStamp { get; set; }

    public DateTime CreatedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User User { get; set; } = null!;
}
