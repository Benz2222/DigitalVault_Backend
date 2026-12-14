using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class ExecutorAssignmentRepository : IExecutorAssignmentRepository
{
    private const string ExecutorRoleName = "Executor";

    private readonly AppDbContext _context;

    public ExecutorAssignmentRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<ExecutorAssignment?> GetOpenByVaultAsync(int vaultId, CancellationToken ct = default)
        => _context.ExecutorAssignments
            .Include(e => e.Executor)
            .Include(e => e.Vault)
                .ThenInclude(v => v.Owner)
            .FirstOrDefaultAsync(e => e.VaultId == vaultId
                && (e.Status == ExecutorAssignmentStatus.Pending || e.Status == ExecutorAssignmentStatus.Active), ct);

    public Task<ExecutorAssignment?> GetActiveByVaultAsync(int vaultId, CancellationToken ct = default)
        => _context.ExecutorAssignments
            .Include(e => e.Executor)
            .Include(e => e.Vault)
                .ThenInclude(v => v.Owner)
            .FirstOrDefaultAsync(e => e.VaultId == vaultId && e.Status == ExecutorAssignmentStatus.Active, ct);

    public Task<ExecutorAssignment?> GetByIdForExecutorAsync(int assignmentId, int executorUserId, CancellationToken ct = default)
        => _context.ExecutorAssignments
            .Include(e => e.Executor)
            .Include(e => e.Vault)
                .ThenInclude(v => v.Owner)
            .FirstOrDefaultAsync(e => e.ExecutorAssignmentId == assignmentId && e.ExecutorId == executorUserId, ct);

    public Task<ExecutorAssignment?> GetOpenByIdForExecutorAsync(int assignmentId, int executorUserId, CancellationToken ct = default)
        => _context.ExecutorAssignments
            .Include(e => e.Executor)
            .Include(e => e.Vault)
                .ThenInclude(v => v.Owner)
            .FirstOrDefaultAsync(e => e.ExecutorAssignmentId == assignmentId
                && e.ExecutorId == executorUserId
                && (e.Status == ExecutorAssignmentStatus.Pending || e.Status == ExecutorAssignmentStatus.Active), ct);

    public async Task<(IReadOnlyList<ExecutorAssignment> Items, int TotalCount)> ListByExecutorAsync(
        int executorUserId, ExecutorAssignmentStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize;

        var query = _context.ExecutorAssignments.AsNoTracking()
            .Include(e => e.Executor)
            .Include(e => e.Vault)
                .ThenInclude(v => v.Owner)
            .Where(e => e.ExecutorId == executorUserId);

        if (status.HasValue)
        {
            query = query.Where(e => e.Status == status.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(e => e.AssignedAt)
            .ThenByDescending(e => e.ExecutorAssignmentId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<IReadOnlyList<ExecutorAssignment>> ListByVaultAsync(int vaultId, CancellationToken ct = default)
        => await _context.ExecutorAssignments.AsNoTracking()
            .Include(e => e.Executor)
            .Include(e => e.Vault)
                .ThenInclude(v => v.Owner)
            .Where(e => e.VaultId == vaultId)
            .OrderByDescending(e => e.AssignedAt)
            .ThenByDescending(e => e.ExecutorAssignmentId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ExecutorCandidateSnapshot>> GetEligibleCandidatesAsync(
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
                && u.Roles.Any(r => r.RoleName == ExecutorRoleName)
                && u.ProfessionalProfile != null
                && u.ProfessionalProfile.ProfessionType == ProfessionalType.Executor
                && u.ProfessionalProfile.VerifiedAt != null
                && (u.Authentication == null || u.Authentication.LockedUntil == null || u.Authentication.LockedUntil <= now)
                && !_context.BeneficiaryAssignments.Any(ba =>
                    ba.Asset.VaultId == vaultId
                    && ba.Status == BeneficiaryAssignmentStatus.Active
                    && ba.BeneficiaryId == u.UserId)
                && !_context.ExecutorAssignments.Any(ea =>
                    ea.VaultId == vaultId
                    && ea.ExecutorId == u.UserId
                    && (ea.Status == ExecutorAssignmentStatus.Declined
                        || ea.Status == ExecutorAssignmentStatus.Revoked
                        || ea.Status == ExecutorAssignmentStatus.Replaced
                        || ea.Status == ExecutorAssignmentStatus.Pending
                        || ea.Status == ExecutorAssignmentStatus.Active))
                && u.ExecutorAssignments.Count(ea =>
                    ea.Status == ExecutorAssignmentStatus.Pending || ea.Status == ExecutorAssignmentStatus.Active)
                    < (u.ProfessionalProfile != null ? u.ProfessionalProfile.MaxActiveCases : maxActiveCases)
                && (u.ProfessionalProfile == null || u.ProfessionalProfile.IsAcceptingCases))
            .OrderBy(u => u.UserId)
            .Select(u => new ExecutorCandidateSnapshot(
                u.UserId,
                u.FullName,
                u.Email,
                u.Status,
                u.Authentication != null ? u.Authentication.LockedUntil : null,
                true,
                false,
                false,
                u.ExecutorAssignments.Count(ea =>
                    ea.Status == ExecutorAssignmentStatus.Pending || ea.Status == ExecutorAssignmentStatus.Active),
                false,
                false,
                u.ProfessionalProfile == null || u.ProfessionalProfile.IsAcceptingCases,
                u.ProfessionalProfile != null ? u.ProfessionalProfile.MaxActiveCases : null,
                true))
            .ToListAsync(ct);
    }

    public async Task<PagedRows<EligibleExecutorRow>> GetEligibleExecutorsPageAsync(
        int ownerId, int? vaultId, int maxActiveCases, DateTime now, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.Users.AsNoTracking()
            .Where(u => u.Status == UserStatus.Active
                && u.UserId != ownerId
                && u.Roles.Any(r => r.RoleName == ExecutorRoleName)
                && u.ProfessionalProfile != null
                && u.ProfessionalProfile.ProfessionType == ProfessionalType.Executor
                && u.ProfessionalProfile.VerifiedAt != null
                && (u.Authentication == null || u.Authentication.LockedUntil == null || u.Authentication.LockedUntil <= now)
                && u.ExecutorAssignments.Count(ea =>
                    ea.Status == ExecutorAssignmentStatus.Pending || ea.Status == ExecutorAssignmentStatus.Active)
                    < (u.ProfessionalProfile != null ? u.ProfessionalProfile.MaxActiveCases : maxActiveCases)
                && (u.ProfessionalProfile == null || u.ProfessionalProfile.IsAcceptingCases));

        if (vaultId.HasValue)
        {
            var vid = vaultId.Value;
            query = query.Where(u =>
                !_context.BeneficiaryAssignments.Any(ba =>
                    ba.Asset.VaultId == vid
                    && ba.Status == BeneficiaryAssignmentStatus.Active
                    && ba.BeneficiaryId == u.UserId)
                && !_context.ExecutorAssignments.Any(ea =>
                    ea.VaultId == vid
                    && ea.ExecutorId == u.UserId
                    && (ea.Status == ExecutorAssignmentStatus.Declined
                        || ea.Status == ExecutorAssignmentStatus.Revoked
                        || ea.Status == ExecutorAssignmentStatus.Replaced
                        || ea.Status == ExecutorAssignmentStatus.Pending
                        || ea.Status == ExecutorAssignmentStatus.Active)));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLike(search.Trim())}%";
            query = query.Where(u => EF.Functions.ILike(u.FullName, pattern, "\\"));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(u => u.FullName)
            .ThenBy(u => u.UserId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(u => new EligibleExecutorRow(u.UserId, u.FullName))
            .ToListAsync(ct);

        return new PagedRows<EligibleExecutorRow>(items, total);
    }

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public async Task<ExecutorCandidateSnapshot?> GetCandidateSnapshotAsync(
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
            .Select(u => new ExecutorCandidateSnapshot(
                u.UserId,
                u.FullName,
                u.Email,
                u.Status,
                u.Authentication != null ? u.Authentication.LockedUntil : null,
                u.Roles.Any(r => r.RoleName == ExecutorRoleName),
                u.UserId == ownerId.Value,
                _context.BeneficiaryAssignments.Any(ba =>
                    ba.Asset.VaultId == vaultId
                    && ba.Status == BeneficiaryAssignmentStatus.Active
                    && ba.BeneficiaryId == u.UserId),
                u.ExecutorAssignments.Count(ea =>
                    ea.Status == ExecutorAssignmentStatus.Pending || ea.Status == ExecutorAssignmentStatus.Active),
                _context.ExecutorAssignments.Any(ea =>
                    ea.VaultId == vaultId
                    && ea.ExecutorId == u.UserId
                    && (ea.Status == ExecutorAssignmentStatus.Declined
                        || ea.Status == ExecutorAssignmentStatus.Revoked
                        || ea.Status == ExecutorAssignmentStatus.Replaced)),
                _context.ExecutorAssignments.Any(ea =>
                    ea.VaultId == vaultId
                    && ea.ExecutorId == u.UserId
                    && (ea.Status == ExecutorAssignmentStatus.Pending || ea.Status == ExecutorAssignmentStatus.Active)),
                u.ProfessionalProfile == null || u.ProfessionalProfile.IsAcceptingCases,
                u.ProfessionalProfile != null ? u.ProfessionalProfile.MaxActiveCases : null,
                u.ProfessionalProfile != null
                    && u.ProfessionalProfile.ProfessionType == ProfessionalType.Executor
                    && u.ProfessionalProfile.VerifiedAt != null))
            .FirstOrDefaultAsync(ct);
    }

    public Task<List<ExecutorAssignment>> GetExpiredPendingAsync(DateTime now, int batchSize, CancellationToken ct = default)
        => _context.ExecutorAssignments
            .Include(e => e.Executor)
            .Include(e => e.Vault)
                .ThenInclude(v => v.Owner)
            .Where(e => e.Status == ExecutorAssignmentStatus.Pending
                && e.AcceptDeadline != null
                && e.AcceptDeadline <= now)
            .OrderBy(e => e.AcceptDeadline)
            .Take(batchSize)
            .ToListAsync(ct);

    public void Add(ExecutorAssignment assignment) => _context.ExecutorAssignments.Add(assignment);

    public void SetExpectedConcurrencyStamp(ExecutorAssignment assignment, Guid expectedStamp)
        => _context.SetExpectedConcurrencyStamp(assignment, expectedStamp);
}
