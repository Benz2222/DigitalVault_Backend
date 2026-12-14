using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class HandoverRequestRepository : IHandoverRequestRepository
{
    private readonly AppDbContext _context;

    public HandoverRequestRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<HandoverRequest?> GetByIdAsync(int requestId, CancellationToken ct = default)
        => _context.HandoverRequests
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Executor)
            .Include(r => r.HandoverDocuments)
            .Include(r => r.LegalVerifications)
                .ThenInclude(v => v.Verifier)
            .Include(r => r.HandoverCases)
            .FirstOrDefaultAsync(r => r.RequestId == requestId, ct);

    public Task<HandoverRequest?> GetByIdForOwnerAsync(int requestId, int ownerId, CancellationToken ct = default)
        => _context.HandoverRequests
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Executor)
            .FirstOrDefaultAsync(r => r.RequestId == requestId && r.Vault.OwnerId == ownerId, ct);

    public Task<HandoverRequest?> GetByIdForExecutorAsync(int requestId, int executorUserId, CancellationToken ct = default)
        => _context.HandoverRequests
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Executor)
            .Include(r => r.HandoverDocuments)
            .Include(r => r.LegalVerifications)
            .FirstOrDefaultAsync(r => r.RequestId == requestId && r.ExecutorId == executorUserId, ct);

    public Task<HandoverRequest?> GetDetailForExecutorAsync(int requestId, int executorUserId, CancellationToken ct = default)
        => _context.HandoverRequests
            .AsNoTracking()
            .AsSplitQuery()
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Vault)
                .ThenInclude(v => v.DigitalAssets)
                    .ThenInclude(a => a.EncryptionKeys)
            .Include(r => r.Vault)
                .ThenInclude(v => v.DigitalAssets)
                    .ThenInclude(a => a.BeneficiaryAssignments)
                        .ThenInclude(ba => ba.Beneficiary)
            .Include(r => r.Executor)
            .Include(r => r.HandoverDocuments)
            .Include(r => r.LegalVerifications)
                .ThenInclude(v => v.Verifier)
            .Include(r => r.HandoverCases)
            .Include(r => r.StatusHistories)
                .ThenInclude(h => h.ActorUser)
            .FirstOrDefaultAsync(r => r.RequestId == requestId && r.ExecutorId == executorUserId, ct);

    public Task<HandoverRequest?> GetByIdForLegalDecisionAsync(int requestId, CancellationToken ct = default)
        => _context.HandoverRequests
            .AsSplitQuery()
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Executor)
            .Include(r => r.HandoverDocuments)
            .Include(r => r.LegalVerifications)
                .ThenInclude(v => v.DigitalSignatures)
                    .ThenInclude(s => s.SigningKey)
            .Include(r => r.HandoverCases)
            .FirstOrDefaultAsync(r => r.RequestId == requestId, ct);

    public Task<HandoverRequest?> GetDetailForLegalVerifierAsync(int requestId, int verifierUserId, CancellationToken ct = default)
        => _context.HandoverRequests
            .AsNoTracking()
            .AsSplitQuery()
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Vault)
                .ThenInclude(v => v.DigitalAssets)
                    .ThenInclude(a => a.BeneficiaryAssignments)
                        .ThenInclude(ba => ba.Beneficiary)
            .Include(r => r.Executor)
            .Include(r => r.HandoverDocuments)
            .Include(r => r.LegalVerifications)
                .ThenInclude(v => v.Verifier)
            .Include(r => r.LegalVerifications)
                .ThenInclude(v => v.DigitalSignatures)
                    .ThenInclude(s => s.SigningKey)
            .Include(r => r.StatusHistories)
                .ThenInclude(h => h.ActorUser)
            .FirstOrDefaultAsync(r => r.RequestId == requestId
                && r.LegalVerifications.Any(v => v.VerifierId == verifierUserId), ct);

    public Task<HandoverRequest?> GetForLegalAccessAsync(int requestId, int verifierUserId, CancellationToken ct = default)
        => _context.HandoverRequests
            .AsNoTracking()
            .Include(r => r.LegalVerifications)
            .FirstOrDefaultAsync(r => r.RequestId == requestId
                && r.LegalVerifications.Any(v => v.VerifierId == verifierUserId), ct);

    public Task<HandoverRequest?> GetByIdForTimelineAsync(int requestId, CancellationToken ct = default)
        => _context.HandoverRequests
            .AsNoTracking()
            .Include(r => r.Vault)
            .Include(r => r.LegalVerifications)
            .FirstOrDefaultAsync(r => r.RequestId == requestId, ct);

    public Task<HandoverRequest?> GetByIdForConversationAsync(int requestId, CancellationToken ct = default)
        => _context.HandoverRequests
            .AsNoTracking()
            .AsSplitQuery()
            .Include(r => r.Vault)
            .Include(r => r.Executor)
            .Include(r => r.LegalVerifications)
                .ThenInclude(v => v.Verifier)
            .FirstOrDefaultAsync(r => r.RequestId == requestId, ct);

    public Task<HandoverRequest?> GetOpenByVaultAsync(int vaultId, CancellationToken ct = default)
        => _context.HandoverRequests
            .Include(r => r.Vault)
            .FirstOrDefaultAsync(r => r.VaultId == vaultId && StatusSets.OpenHandoverRequest.Contains(r.Status), ct);

    public Task<bool> HasOpenForVaultAsync(int vaultId, CancellationToken ct = default)
        => _context.HandoverRequests.AsNoTracking()
            .AnyAsync(r => r.VaultId == vaultId && StatusSets.OpenHandoverRequest.Contains(r.Status), ct);

    public Task<bool> CaseNumberExistsAsync(string caseNumber, CancellationToken ct = default)
        => _context.HandoverRequests.AsNoTracking()
            .AnyAsync(r => r.CaseNumber == caseNumber, ct);

    public Task<HandoverCase?> GetCaseForBeneficiaryAsync(int handoverId, int beneficiaryId, CancellationToken ct = default)
        => _context.HandoverCases
            .Include(c => c.Assignment)
                .ThenInclude(a => a.Asset)
            .Include(c => c.Request)
                .ThenInclude(r => r.Vault)
            .Include(c => c.Request)
                .ThenInclude(r => r.Executor)
            .FirstOrDefaultAsync(c => c.HandoverId == handoverId && c.Assignment.BeneficiaryId == beneficiaryId, ct);

    public Task<bool> HasUnreceivedCasesAsync(int requestId, int excludeHandoverId, CancellationToken ct = default)
        => _context.HandoverCases.AsNoTracking()
            .AnyAsync(c => c.RequestId == requestId
                && c.HandoverId != excludeHandoverId
                && c.Status != HandoverCaseStatus.Received, ct);

    public Task<HandoverDocument?> GetActiveDeathCertificateAsync(int requestId, CancellationToken ct = default)
        => _context.HandoverDocuments
            .FirstOrDefaultAsync(d => d.RequestId == requestId
                && d.DocumentType == HandoverDocumentType.DeathCertificate
                && d.Status == HandoverDocumentStatus.Active, ct);

    public Task<bool> HasActiveEvidenceAsync(int requestId, CancellationToken ct = default)
        => _context.HandoverDocuments.AsNoTracking()
            .AnyAsync(d => d.RequestId == requestId
                && d.Status == HandoverDocumentStatus.Active
                && (d.DocumentType == HandoverDocumentType.DeathCertificate
                    || d.DocumentType == HandoverDocumentType.SupportingEvidence
                    || d.DocumentType == HandoverDocumentType.AdditionalInformation), ct);

    public async Task<IReadOnlyList<HandoverDocument>> ListDocumentsAsync(int requestId, CancellationToken ct = default)
        => await _context.HandoverDocuments.AsNoTracking()
            .Where(d => d.RequestId == requestId)
            .OrderByDescending(d => d.CreatedAt)
            .ThenByDescending(d => d.HandoverDocumentId)
            .ToListAsync(ct);

    public Task<HandoverDocument?> GetDocumentForRequestAsync(int requestId, int documentId, CancellationToken ct = default)
        => _context.HandoverDocuments
            .FirstOrDefaultAsync(d => d.RequestId == requestId && d.HandoverDocumentId == documentId, ct);

    public Task<List<HandoverRequest>> GetExpiredPendingExecutorAsync(DateTime now, int batchSize, CancellationToken ct = default)
        => _context.HandoverRequests
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Executor)
            .Where(r => r.Status == HandoverRequestStatus.Pending_Executor
                && r.ExecutorAcceptDeadline != null
                && r.ExecutorAcceptDeadline <= now)
            .OrderBy(r => r.ExecutorAcceptDeadline)
            .Take(batchSize)
            .ToListAsync(ct);

    public Task<List<HandoverRequest>> GetApprovedReadyForReleaseAsync(DateTime releaseBeforeUtc, int batchSize, CancellationToken ct = default)
        => _context.HandoverRequests
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.LegalVerifications)
            .Include(r => r.Executor)
            .Where(r => r.Status == HandoverRequestStatus.Approved
                && r.CompletedAt == null
                && r.LegalVerifications.Any(v =>
                    v.Status == LegalVerificationStatus.Approved
                    && v.ReviewedAt != null
                    && v.ReviewedAt <= releaseBeforeUtc))
            .OrderBy(r => r.RequestId)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<(IReadOnlyList<HandoverRequest> Items, int TotalCount)> ListByExecutorAsync(
        int executorUserId, HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize;

        var query = _context.HandoverRequests.AsNoTracking()
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Executor)
            .Where(r => r.ExecutorId == executorUserId);

        if (status.HasValue)
        {
            query = query.Where(r => r.Status == status.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(r => r.InitiatedAt)
            .ThenByDescending(r => r.RequestId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<(IReadOnlyList<HandoverRequest> Items, int TotalCount)> ListByVerifierAsync(
        int verifierUserId, HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize;

        var query = _context.HandoverRequests.AsNoTracking()
            .AsSplitQuery()
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Executor)
            .Include(r => r.LegalVerifications)
            .Where(r => r.LegalVerifications.Any(v => v.VerifierId == verifierUserId));

        if (status.HasValue)
        {
            query = query.Where(r => r.Status == status.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(r => r.SubmittedAt ?? r.InitiatedAt)
            .ThenByDescending(r => r.RequestId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<(IReadOnlyList<HandoverRequest> Items, int TotalCount)> ListAllAsync(
        HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize;

        var query = _context.HandoverRequests.AsNoTracking()
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Executor)
            .AsQueryable();

        if (status.HasValue)
        {
            query = query.Where(r => r.Status == status.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(r => r.InitiatedAt)
            .ThenByDescending(r => r.RequestId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<IReadOnlySet<int>> GetExistingCaseAssignmentIdsAsync(int requestId, CancellationToken ct = default)
    {
        var ids = await _context.HandoverCases.AsNoTracking()
            .Where(c => c.RequestId == requestId)
            .Select(c => c.AssignmentId)
            .ToListAsync(ct);

        return ids.ToHashSet();
    }

    public async Task<IReadOnlyList<HandoverStatusHistory>> ListStatusHistoryAsync(int requestId, CancellationToken ct = default)
        => await _context.HandoverStatusHistories.AsNoTracking()
            .Include(h => h.ActorUser)
            .Where(h => h.RequestId == requestId)
            .OrderBy(h => h.OccurredAt)
            .ThenBy(h => h.HistoryId)
            .ToListAsync(ct);

    public void Add(HandoverRequest request) => _context.HandoverRequests.Add(request);

    public void AddDocument(HandoverDocument document) => _context.HandoverDocuments.Add(document);

    public void AddStatusHistory(HandoverStatusHistory history) => _context.HandoverStatusHistories.Add(history);

    public void AddCase(HandoverCase handoverCase) => _context.HandoverCases.Add(handoverCase);

    public void AddReceipt(BeneficiaryReceipt receipt) => _context.BeneficiaryReceipts.Add(receipt);

    public void SetExpectedConcurrencyStamp(HandoverRequest request, Guid expectedStamp)
        => _context.SetExpectedConcurrencyStamp(request, expectedStamp);
}
