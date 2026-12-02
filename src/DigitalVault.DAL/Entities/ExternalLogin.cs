namespace DigitalVault.DAL.Entities;

/// <summary>Link between a user and an identity at an external provider (matched by the provider's stable subject, never by email).</summary>
public partial class ExternalLogin : IHasCreatedAt
{
    public const string GoogleProvider = "Google";

    public int ExternalLoginId { get; set; }

    public int UserId { get; set; }

    /// <summary>Provider name, e.g. <see cref="GoogleProvider"/>.</summary>
    public string Provider { get; set; } = null!;

    /// <summary>The provider's immutable user id (the OIDC <c>sub</c> claim).</summary>
    public string ProviderSubject { get; set; } = null!;

    /// <summary>When the link was made.</summary>
    public DateTime CreatedAt { get; set; }

    public virtual User User { get; set; } = null!;
}
