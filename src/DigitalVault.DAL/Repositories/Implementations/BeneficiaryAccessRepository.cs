using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class BeneficiaryAccessRepository : IBeneficiaryAccessRepository
{
    private static readonly HandoverCaseStatus[] GrantStatuses = [HandoverCaseStatus.In_Progress, HandoverCaseStatus.Received];

    private readonly AppDbContext _context;

    public BeneficiaryAccessRepository(AppDbContext context)
    {
        _context = context;
    }

    private IQueryable<HandoverCase> Grants(int beneficiaryId)
    {
        var statuses = GrantStatuses;
        return _context.HandoverCases.Where(c => c.Assignment.BeneficiaryId == beneficiaryId && statuses.Contains(c.Status));
    }

    public async Task<IReadOnlyList<DesignationRow>> GetDesignationsAsync(int beneficiaryId, CancellationToken ct = default)
    {
        // One flat row per allocation, reduced to one row per vault in memory (a beneficiary has few allocations).
        var rows = await _context.BeneficiaryAssignments.AsNoTracking()
            .Where(b => b.BeneficiaryId == beneficiaryId && b.Status == BeneficiaryAssignmentStatus.Active
                && b.Asset.Status == AssetStatus.Active)
            .Select(b => new { b.Asset.VaultId, b.Asset.Vault.VaultName, OwnerName = b.Asset.Vault.Owner.FullName, b.Asset.Vault.Status })
            .ToListAsync(ct);
        return rows
            .GroupBy(r => r.VaultId)
            .Select(g => g.First())
            .OrderBy(r => r.VaultName, StringComparer.Ordinal).ThenBy(r => r.VaultId)
            .Select(r => new DesignationRow(r.VaultId, r.VaultName, r.OwnerName, r.Status))
            .ToList();
    }

    public async Task<PagedRows<GrantRow>> GetGrantsPageAsync(int beneficiaryId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = Grants(beneficiaryId).AsNoTracking();
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(c => c.GrantedAt).ThenByDescending(c => c.HandoverId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(c => new GrantRow(c.HandoverId, c.Assignment.AssetId, c.Assignment.Asset.AssetName, c.Assignment.Asset.AssetType,
                c.Assignment.Allocation, c.Assignment.Asset.VaultId, c.Assignment.Asset.Vault.VaultName, c.RequestId,
                c.Request.CaseNumber, c.Status, c.GrantedAt, c.ReceivedAt))
            .ToListAsync(ct);
        return new PagedRows<GrantRow>(items, total);
    }

    public Task<bool> GrantExistsAsync(int grantId, int beneficiaryId, CancellationToken ct = default)
        => Grants(beneficiaryId).AsNoTracking().AnyAsync(c => c.HandoverId == grantId, ct);

    public Task<HandoverCase?> GetGrantAsync(int grantId, int beneficiaryId, CancellationToken ct = default)
        => Grants(beneficiaryId)
            .Include(c => c.Request)
            .Include(c => c.Assignment).ThenInclude(a => a.Asset).ThenInclude(a => a.Vault)
            .FirstOrDefaultAsync(c => c.HandoverId == grantId, ct);

    public async Task<IReadOnlyList<DocumentRow>> ListGrantDocumentsAsync(int grantId, int beneficiaryId, CancellationToken ct = default)
        => await Grants(beneficiaryId).AsNoTracking()
            .Where(c => c.HandoverId == grantId)
            .SelectMany(c => c.Assignment.Asset.AssetDocuments)
            .Where(d => d.Status == AssetDocumentStatus.Active)
            .OrderBy(d => d.UploadedAt).ThenBy(d => d.DocumentId)
            .Select(d => new DocumentRow(d.DocumentId, d.AssetId, d.FileName, d.DocumentType, d.FileType, d.SizeBytes, d.Sha256, d.UploadedAt))
            .ToListAsync(ct);

    public Task<GrantDocumentRow?> GetGrantDocumentAsync(int grantId, int beneficiaryId, int documentId, CancellationToken ct = default)
        => Grants(beneficiaryId).AsNoTracking()
            .Where(c => c.HandoverId == grantId)
            .SelectMany(c => c.Assignment.Asset.AssetDocuments)
            .Where(d => d.DocumentId == documentId && d.Status == AssetDocumentStatus.Active)
            .Select(d => new GrantDocumentRow(d.DocumentId, d.AssetId, d.Asset.Vault.OwnerId, d.FileName, d.FileType, d.StoragePath, d.Sha256))
            .FirstOrDefaultAsync(ct);

    public async Task<DateTime?> GetLatestSuccessfulAuditTimeAsync(int userId, string action, CancellationToken ct = default)
        => await _context.AuditLogs.AsNoTracking()
            .Where(l => l.UserId == userId && l.Action == action && l.Result == "Success")
            .OrderByDescending(l => l.Timestamp)
            .Select(l => (DateTime?)l.Timestamp)
            .FirstOrDefaultAsync(ct);
}
