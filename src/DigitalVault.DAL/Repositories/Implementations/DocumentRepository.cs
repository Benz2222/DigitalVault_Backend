using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class DocumentRepository : IDocumentRepository
{
    private readonly AppDbContext _context;

    public DocumentRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<DocumentRow>> ListActiveAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default)
        => await Owned(_context.AssetDocuments.AsNoTracking(), vaultId, assetId, ownerId)
            .OrderBy(d => d.UploadedAt).ThenBy(d => d.DocumentId)
            .Select(d => new DocumentRow(d.DocumentId, d.AssetId, d.FileName, d.DocumentType, d.FileType, d.SizeBytes, d.Sha256, d.UploadedAt))
            .ToListAsync(ct);

    public Task<int> CountActiveAsync(int assetId, CancellationToken ct = default)
        => _context.AssetDocuments.AsNoTracking()
            .CountAsync(d => d.AssetId == assetId && d.Status == AssetDocumentStatus.Active, ct);

    public async Task<long> SumSizeByUploaderAsync(int uploaderId, CancellationToken ct = default)
        => await _context.AssetDocuments.AsNoTracking()
            .Where(d => d.UploadedBy == uploaderId)
            .SumAsync(d => (long?)d.SizeBytes, ct) ?? 0;

    public Task<AssetDocument?> GetOwnedAsync(int vaultId, int assetId, int documentId, int ownerId, CancellationToken ct = default)
        => Owned(_context.AssetDocuments.AsNoTracking(), vaultId, assetId, ownerId)
            .FirstOrDefaultAsync(d => d.DocumentId == documentId, ct);

    public Task<AssetDocument?> GetOwnedForUpdateAsync(int vaultId, int assetId, int documentId, int ownerId, CancellationToken ct = default)
        => Owned(_context.AssetDocuments, vaultId, assetId, ownerId)
            .FirstOrDefaultAsync(d => d.DocumentId == documentId, ct);

    public Task<List<AssetDocument>> GetActiveByAssetForUpdateAsync(int assetId, CancellationToken ct = default)
        => _context.AssetDocuments
            .Where(d => d.AssetId == assetId && d.Status == AssetDocumentStatus.Active)
            .ToListAsync(ct);

    public Task<List<AssetDocument>> GetActiveByVaultForUpdateAsync(int vaultId, CancellationToken ct = default)
        => _context.AssetDocuments
            .Where(d => d.Asset.VaultId == vaultId && d.Status == AssetDocumentStatus.Active)
            .ToListAsync(ct);

    public void Add(AssetDocument document) => _context.AssetDocuments.Add(document);

    private static IQueryable<AssetDocument> Owned(IQueryable<AssetDocument> query, int vaultId, int assetId, int ownerId)
        => query.Where(d => d.AssetId == assetId
                            && d.Status == AssetDocumentStatus.Active
                            && d.Asset.VaultId == vaultId
                            && d.Asset.Status == AssetStatus.Active
                            && d.Asset.Vault.OwnerId == ownerId);
}
