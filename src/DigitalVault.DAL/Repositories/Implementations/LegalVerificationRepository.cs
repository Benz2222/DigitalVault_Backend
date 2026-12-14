using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class LegalVerificationRepository : ILegalVerificationRepository
{
    private const string LegalVerifierRoleName = "LegalVerifier";

    private readonly AppDbContext _context;

    public LegalVerificationRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<LegalVerification?> GetByIdForVerifierAsync(int verificationId, int verifierUserId, CancellationToken ct = default)
        => _context.LegalVerifications
            .Include(v => v.Request)
                .ThenInclude(r => r.Vault)
            .FirstOrDefaultAsync(v => v.VerificationId == verificationId && v.VerifierId == verifierUserId, ct);

    public Task<LegalVerification?> GetPendingByRequestForVerifierAsync(int requestId, int verifierUserId, CancellationToken ct = default)
        => _context.LegalVerifications
            .Include(v => v.Request)
                .ThenInclude(r => r.Vault)
            .FirstOrDefaultAsync(v => v.RequestId == requestId
                && v.VerifierId == verifierUserId
                && v.Status == LegalVerificationStatus.Pending, ct);

    public Task<LegalVerification?> GetPendingByRequestAsync(int requestId, CancellationToken ct = default)
        => _context.LegalVerifications
            .Include(v => v.Verifier)
            .FirstOrDefaultAsync(v => v.RequestId == requestId && v.Status == LegalVerificationStatus.Pending, ct);

    public Task<LegalVerification?> GetLatestByRequestAsync(int requestId, CancellationToken ct = default)
        => _context.LegalVerifications.AsNoTracking()
            .Include(v => v.Verifier)
            .Where(v => v.RequestId == requestId)
            .OrderByDescending(v => v.Round)
            .FirstOrDefaultAsync(ct);

    public async Task<int> GetMaxRoundAsync(int requestId, CancellationToken ct = default)
        => await _context.LegalVerifications.AsNoTracking()
            .Where(v => v.RequestId == requestId)
            .Select(v => (int?)v.Round)
            .MaxAsync(ct) ?? 0;

    public async Task<(IReadOnlyList<LegalVerification> Items, int TotalCount)> ListByVerifierAsync(
        int verifierUserId, LegalVerificationStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize;

        var query = _context.LegalVerifications.AsNoTracking()
            .Include(v => v.Request)
                .ThenInclude(r => r.Vault)
                    .ThenInclude(vl => vl.Owner)
            .Where(v => v.VerifierId == verifierUserId);

        if (status.HasValue)
        {
            query = query.Where(v => v.Status == status.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(v => v.SubmittedAt)
            .ThenByDescending(v => v.VerificationId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<(IReadOnlyList<LegalVerification> Items, int TotalCount)> ListHistoryByVerifierAsync(
        int verifierUserId, LegalVerificationStatus? decision, int page, int pageSize, CancellationToken ct = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize;

        var query = _context.LegalVerifications.AsNoTracking()
            .AsSplitQuery()
            .Include(v => v.Request)
                .ThenInclude(r => r.Vault)
                    .ThenInclude(vl => vl.Owner)
            .Include(v => v.Request)
                .ThenInclude(r => r.Executor)
            .Include(v => v.DigitalSignatures)
                .ThenInclude(s => s.SigningKey)
            .Where(v => v.VerifierId == verifierUserId && v.Status != LegalVerificationStatus.Pending);

        if (decision.HasValue)
        {
            query = query.Where(v => v.Status == decision.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(v => v.ReviewedAt ?? v.SubmittedAt)
            .ThenByDescending(v => v.VerificationId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<IReadOnlyList<VerifierCandidateSnapshot>> GetEligibleCandidatesAsync(
        int vaultId, int maxActiveCases, DateTime now, CancellationToken ct = default)
    {
        var ownerId = await _context.DigitalVaults.AsNoTracking()
            .Where(v => v.VaultId == vaultId)
            .Select(v => (int?)v.OwnerId)
            .FirstOrDefaultAsync(ct);

        if (ownerId is null)
        {
            return [];
        }

        return await _context.Users.AsNoTracking()
            .Where(u => u.Status == UserStatus.Active
                && u.UserId != ownerId.Value
                && u.Roles.Any(r => r.RoleName == LegalVerifierRoleName)
                && (u.Authentication == null || u.Authentication.LockedUntil == null || u.Authentication.LockedUntil <= now)
                && !_context.BeneficiaryAssignments.Any(ba =>
                    ba.Asset.VaultId == vaultId
                    && ba.Status == BeneficiaryAssignmentStatus.Active
                    && ba.BeneficiaryId == u.UserId)
                && !_context.ExecutorAssignments.Any(ea =>
                    ea.VaultId == vaultId
                    && ea.ExecutorId == u.UserId
                    && (ea.Status == ExecutorAssignmentStatus.Pending || ea.Status == ExecutorAssignmentStatus.Active))
                && !_context.HandoverRequests.Any(hr =>
                    hr.VaultId == vaultId
                    && hr.ExecutorId == u.UserId
                    && StatusSets.OpenHandoverRequest.Contains(hr.Status))
                && u.LegalVerifications.Count(lv => lv.Status == LegalVerificationStatus.Pending && lv.Request.Status == HandoverRequestStatus.Pending_Legal)
                    < (u.ProfessionalProfile != null ? u.ProfessionalProfile.MaxActiveCases : maxActiveCases)
                && (u.ProfessionalProfile == null || u.ProfessionalProfile.IsAcceptingCases))
            .OrderBy(u => u.UserId)
            .Select(u => new VerifierCandidateSnapshot(
                u.UserId,
                u.FullName,
                u.Email,
                u.Status,
                u.Authentication != null ? u.Authentication.LockedUntil : null,
                true,
                false,
                u.LegalVerifications.Count(lv => lv.Status == LegalVerificationStatus.Pending && lv.Request.Status == HandoverRequestStatus.Pending_Legal),
                u.SigningKeys.Any(k => k.Status == SigningKeyStatus.Active && (k.ExpiresAt == null || k.ExpiresAt > now)),
                u.ProfessionalProfile == null || u.ProfessionalProfile.IsAcceptingCases,
                u.ProfessionalProfile != null ? u.ProfessionalProfile.MaxActiveCases : null))
            .ToListAsync(ct);
    }

    public async Task<VerifierCandidateSnapshot?> GetCandidateSnapshotAsync(
        int userId, int vaultId, DateTime now, CancellationToken ct = default)
    {
        var ownerId = await _context.DigitalVaults.AsNoTracking()
            .Where(v => v.VaultId == vaultId)
            .Select(v => (int?)v.OwnerId)
            .FirstOrDefaultAsync(ct);

        if (ownerId is null)
        {
            return null;
        }

        return await _context.Users.AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => new VerifierCandidateSnapshot(
                u.UserId,
                u.FullName,
                u.Email,
                u.Status,
                u.Authentication != null ? u.Authentication.LockedUntil : null,
                u.Roles.Any(r => r.RoleName == LegalVerifierRoleName),
                u.UserId == ownerId.Value
                    || _context.BeneficiaryAssignments.Any(ba =>
                        ba.Asset.VaultId == vaultId
                        && ba.Status == BeneficiaryAssignmentStatus.Active
                        && ba.BeneficiaryId == u.UserId)
                    || _context.ExecutorAssignments.Any(ea =>
                        ea.VaultId == vaultId
                        && ea.ExecutorId == u.UserId
                        && (ea.Status == ExecutorAssignmentStatus.Pending || ea.Status == ExecutorAssignmentStatus.Active))
                    || _context.HandoverRequests.Any(hr =>
                        hr.VaultId == vaultId
                        && hr.ExecutorId == u.UserId
                        && StatusSets.OpenHandoverRequest.Contains(hr.Status)),
                u.LegalVerifications.Count(lv => lv.Status == LegalVerificationStatus.Pending && lv.Request.Status == HandoverRequestStatus.Pending_Legal),
                u.SigningKeys.Any(k => k.Status == SigningKeyStatus.Active && (k.ExpiresAt == null || k.ExpiresAt > now)),
                u.ProfessionalProfile == null || u.ProfessionalProfile.IsAcceptingCases,
                u.ProfessionalProfile != null ? u.ProfessionalProfile.MaxActiveCases : null))
            .FirstOrDefaultAsync(ct);
    }

    public Task<SigningKey?> GetActiveSigningKeyAsync(int verifierUserId, CancellationToken ct = default)
        => _context.SigningKeys
            .FirstOrDefaultAsync(k => k.UserId == verifierUserId && k.Status == SigningKeyStatus.Active, ct);

    public async Task<int> GetMaxSigningKeyVersionAsync(int verifierUserId, CancellationToken ct = default)
        => await _context.SigningKeys.AsNoTracking()
            .Where(k => k.UserId == verifierUserId)
            .Select(k => (int?)k.KeyVersion)
            .MaxAsync(ct) ?? 0;

    public void Add(LegalVerification verification) => _context.LegalVerifications.Add(verification);

    public void AddSignature(DigitalSignature signature) => _context.DigitalSignatures.Add(signature);

    public void AddSigningKey(SigningKey signingKey) => _context.SigningKeys.Add(signingKey);

    public void SetExpectedConcurrencyStamp(LegalVerification verification, Guid expectedStamp)
        => _context.SetExpectedConcurrencyStamp(verification, expectedStamp);
}
