using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class SigningKey : IHasCreatedAt, IHasConcurrencyStamp
{
    public int SigningKeyId { get; set; }

    public int UserId { get; set; }

    public int KeyVersion { get; set; }

    public SigningAlgorithm Algorithm { get; set; }

    public string PublicKeyPem { get; set; } = null!;

    public string PublicKeyFingerprint { get; set; } = null!;

    public byte[] PrivateKeyEncrypted { get; set; } = null!;

    public SigningKeyStatus Status { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User User { get; set; } = null!;

    public virtual ICollection<DigitalSignature> DigitalSignatures { get; set; } = new List<DigitalSignature>();
}
