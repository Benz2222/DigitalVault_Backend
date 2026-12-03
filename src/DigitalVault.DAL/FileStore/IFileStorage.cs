namespace DigitalVault.DAL.FileStore;

/// <summary>
/// File blobs kept in PostgreSQL (table STORED_FILES). <see cref="Add"/> only tracks the row: it is written by the
/// same <c>SaveChanges</c> (and transaction) as the metadata that points to it. Callers pass already encrypted bytes.
/// </summary>
public interface IFileStorage
{
    void Add(string storageKey, byte[] content);

    /// <summary>The stored bytes, or null when the key does not exist.</summary>
    Task<byte[]?> GetAsync(string storageKey, CancellationToken ct = default);
}
