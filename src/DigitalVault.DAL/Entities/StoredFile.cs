namespace DigitalVault.DAL.Entities;

/// <summary>
/// An opaque (already encrypted) file stored in the database. Generic on purpose: it has no foreign key, the owner of the
/// file (for example <see cref="AssetDocument.StoragePath"/>) points to <see cref="StorageKey"/>. Insert-only.
/// </summary>
public partial class StoredFile : IHasCreatedAt, IAppendOnly
{
    /// <summary>Random, unguessable key (32 hex characters); never shown to clients.</summary>
    public string StorageKey { get; set; } = null!;

    /// <summary>Stored as binary data (bytea). Never loaded by list queries.</summary>
    public byte[] Content { get; set; } = null!;

    public DateTime CreatedAt { get; set; }
}
