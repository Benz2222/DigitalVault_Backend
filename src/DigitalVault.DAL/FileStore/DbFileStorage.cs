using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.FileStore;

internal sealed class DbFileStorage : IFileStorage
{
    private readonly AppDbContext _context;

    public DbFileStorage(AppDbContext context)
    {
        _context = context;
    }

    public void Add(string storageKey, byte[] content)
        => _context.StoredFiles.Add(new StoredFile { StorageKey = storageKey, Content = content });

    public Task<byte[]?> GetAsync(string storageKey, CancellationToken ct = default)
        => _context.StoredFiles.AsNoTracking()
            .Where(f => f.StorageKey == storageKey)
            .Select(f => f.Content)
            .FirstOrDefaultAsync(ct);
}
