namespace DigitalVault.DAL.BlobStorage;

/// <summary>Local filesystem implementation of <see cref="IHandoverBlobStorage"/> with path traversal protection and atomic temp-file writes.</summary>
public sealed class LocalHandoverBlobStorage : IHandoverBlobStorage
{
    private readonly string _rootPath;
    private readonly string _rootPathWithSeparator;

    public LocalHandoverBlobStorage(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("Storage root path is required.", nameof(rootPath));
        }

        _rootPath = Path.GetFullPath(rootPath);
        Directory.CreateDirectory(_rootPath);
        _rootPathWithSeparator = _rootPath.EndsWith(Path.DirectorySeparatorChar) || _rootPath.EndsWith(Path.AltDirectorySeparatorChar)
            ? _rootPath
            : _rootPath + Path.DirectorySeparatorChar;
    }

    public async Task SaveAsync(string storageKey, Stream encryptedContent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(encryptedContent);
        var targetPath = ResolveSafePath(storageKey);
        var directory = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $"{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true))
            {
                await encryptedContent.CopyToAsync(fs, ct);
                await fs.FlushAsync(ct);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryCleanupTemp(tempPath);
            throw;
        }
    }

    public Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var targetPath = ResolveSafePath(storageKey);
        Stream stream = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true);
        return Task.FromResult(stream);
    }

    public Task<bool> TryDeleteAsync(string storageKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var targetPath = ResolveSafePath(storageKey);
        if (!File.Exists(targetPath))
        {
            return Task.FromResult(false);
        }

        try
        {
            File.Delete(targetPath);
            return Task.FromResult(true);
        }
        catch (FileNotFoundException)
        {
            return Task.FromResult(false);
        }
    }

    public Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var targetPath = ResolveSafePath(storageKey);
        return Task.FromResult(File.Exists(targetPath));
    }

    private string ResolveSafePath(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey) || Path.IsPathRooted(storageKey))
        {
            throw new ArgumentException("Storage key must be a non-empty relative path.", nameof(storageKey));
        }

        var normalized = storageKey
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(_rootPath, normalized));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (!fullPath.StartsWith(_rootPathWithSeparator, comparison) || fullPath.Length <= _rootPathWithSeparator.Length)
        {
            throw new UnauthorizedAccessException("Storage key resolves outside the configured storage root.");
        }

        return fullPath;
    }

    private static void TryCleanupTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch
        {
            // Best-effort cleanup of failed temp write.
        }
    }
}
