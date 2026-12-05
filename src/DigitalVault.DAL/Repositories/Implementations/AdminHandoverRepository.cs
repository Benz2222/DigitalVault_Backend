using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class AdminHandoverRepository : IAdminHandoverRepository
{
    private readonly AppDbContext _context;

    public AdminHandoverRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedRows<HandoverRequest>> ListCasesAsync(
        HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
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
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedRows<HandoverRequest>(items, total);
    }

    public Task<HandoverRequest?> GetCaseDetailAsync(int requestId, CancellationToken ct = default)
        => _context.HandoverRequests.AsNoTracking()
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
            .Include(r => r.HandoverCases)
            .Include(r => r.StatusHistories)
                .ThenInclude(h => h.ActorUser)
            .FirstOrDefaultAsync(r => r.RequestId == requestId, ct);

    public Task<HandoverRequest?> GetCaseForInterventionAsync(int requestId, CancellationToken ct = default)
        => _context.HandoverRequests
            .AsSplitQuery()
            .Include(r => r.Vault)
                .ThenInclude(v => v.Owner)
            .Include(r => r.Executor)
            .Include(r => r.HandoverCases)
                .ThenInclude(c => c.Assignment)
                    .ThenInclude(a => a.Beneficiary)
            .Include(r => r.LegalVerifications)
                .ThenInclude(v => v.Verifier)
            .FirstOrDefaultAsync(r => r.RequestId == requestId, ct);

    public async Task<AdminStatsSnapshot> GetStatsAsync(CancellationToken ct = default)
    {
        var totalUsers = await _context.Users.CountAsync(ct);
        var activeUsers = await _context.Users.CountAsync(u => u.Status == UserStatus.Active, ct);
        var lockedUsers = await _context.Users.CountAsync(u => u.Status == UserStatus.Locked, ct);

        var totalVaults = await _context.DigitalVaults.CountAsync(ct);
        var activeVaults = await _context.DigitalVaults.CountAsync(v => v.Status == VaultStatus.Active, ct);
        var underHandoverVaults = await _context.DigitalVaults.CountAsync(v => v.Status == VaultStatus.UnderHandover, ct);
        var releasedVaults = await _context.DigitalVaults.CountAsync(v => v.Status == VaultStatus.Released, ct);
        var closedVaults = await _context.DigitalVaults.CountAsync(v => v.Status == VaultStatus.Closed, ct);

        var totalCases = await _context.HandoverRequests.CountAsync(ct);
        var openCases = await _context.HandoverRequests.CountAsync(r => StatusSets.OpenHandoverRequest.Contains(r.Status), ct);
        var pendingLegalCases = await _context.HandoverRequests.CountAsync(r => r.Status == HandoverRequestStatus.Pending_Legal, ct);
        var completedCases = await _context.HandoverRequests.CountAsync(r => r.Status == HandoverRequestStatus.Completed, ct);
        var openAlerts = await _context.SecurityAlerts.CountAsync(a => a.Status == SecurityAlertStatus.Open, ct);

        return new AdminStatsSnapshot(
            totalUsers,
            activeUsers,
            lockedUsers,
            totalVaults,
            activeVaults,
            underHandoverVaults,
            releasedVaults,
            closedVaults,
            totalCases,
            openCases,
            pendingLegalCases,
            completedCases,
            openAlerts);
    }
}
