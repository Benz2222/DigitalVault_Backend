using DigitalVault.DAL.Context;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class OwnerHandoverRepository : IOwnerHandoverRepository
{
    private readonly AppDbContext _context;

    public OwnerHandoverRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<ExecutorAssignmentRow>> GetExecutorAssignmentsAsync(int vaultId, CancellationToken ct = default)
        => await _context.ExecutorAssignments.AsNoTracking()
            .Where(e => e.VaultId == vaultId)
            .OrderByDescending(e => e.AssignedAt).ThenByDescending(e => e.ExecutorAssignmentId)
            .Select(e => new ExecutorAssignmentRow(e.ExecutorAssignmentId, e.ExecutorId, e.Executor.FullName,
                e.AssignmentMethod, e.Status, e.AssignedAt, e.RespondedAt, e.EndedAt))
            .ToListAsync(ct);

    public async Task<PagedRows<OwnerHandoverRow>> GetOwnerRequestsPageAsync(int ownerId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.HandoverRequests.AsNoTracking().Where(r => r.Vault.OwnerId == ownerId);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(r => r.InitiatedAt).ThenByDescending(r => r.RequestId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new OwnerHandoverRow(r.RequestId, r.VaultId, r.Vault.VaultName, r.RequestType, r.Status,
                r.InitiatedAt, r.SubmittedAt, r.CompletedAt))
            .ToListAsync(ct);
        return new PagedRows<OwnerHandoverRow>(items, total);
    }

    public Task<bool> HasOpenHandoverAsync(int ownerId, CancellationToken ct = default)
    {
        var open = StatusSets.OpenHandoverRequest;
        return _context.HandoverRequests.AsNoTracking().AnyAsync(r => r.Vault.OwnerId == ownerId && open.Contains(r.Status), ct);
    }
}
