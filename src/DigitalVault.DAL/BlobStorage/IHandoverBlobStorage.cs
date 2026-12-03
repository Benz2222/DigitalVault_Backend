namespace DigitalVault.DAL.BlobStorage;

/// <summary>Stores and reads pre-encrypted binary blobs outside the web root using opaque storage keys.</summary>
public interface IHandoverBlobStorage
{
    Task SaveAsync(string storageKey, Stream encryptedContent, CancellationToken ct = default);

    Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct = default);

    Task<bool> TryDeleteAsync(string storageKey, CancellationToken ct = default);

    Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default);
}
