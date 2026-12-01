using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class DigitalAsset : IHasCreatedAt, IHasUpdatedAt, IHasConcurrencyStamp
{
    public int AssetId { get; set; }

    public int VaultId { get; set; }

    public string AssetName { get; set; } = null!;

    public string AssetType { get; set; } = null!;

    public string? Description { get; set; }

    public AssetStatus Status { get; set; }

    public byte[]? EncryptedPayload { get; set; }

    public byte[]? HandoverInstructionsEncrypted { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual ICollection<AssetDocument> AssetDocuments { get; set; } = new List<AssetDocument>();

    public virtual ICollection<BeneficiaryAssignment> BeneficiaryAssignments { get; set; } = new List<BeneficiaryAssignment>();

    public virtual ICollection<EncryptionKey> EncryptionKeys { get; set; } = new List<EncryptionKey>();

    public virtual Vault Vault { get; set; } = null!;
}
