using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class ProofOfLifeRepository : IProofOfLifeRepository
{
    private readonly AppDbContext _context;

    public ProofOfLifeRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<ProofOfLife?> GetAsync(int userId, CancellationToken ct = default)
        => _context.ProofOfLives.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId, ct);

    public Task<ProofOfLife?> GetForUpdateAsync(int userId, CancellationToken ct = default)
        => _context.ProofOfLives.FirstOrDefaultAsync(p => p.UserId == userId, ct);

    public Task<ProofOfLife?> GetByUserIdAsync(int userId, CancellationToken ct = default)
        => _context.ProofOfLives
            .Include(p => p.User)
            .FirstOrDefaultAsync(p => p.UserId == userId, ct);

    public Task<ProofOfLife?> GetByUserIdReadOnlyAsync(int userId, CancellationToken ct = default)
        => _context.ProofOfLives.AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == userId, ct);

    public Task<List<ProofOfLife>> GetDueForReminderAsync(
        DateTime reminderCutoffUtc, DateTime cooldownCutoffUtc, int batchSize, CancellationToken ct = default)
        => _context.ProofOfLives
            .Include(p => p.User)
            .Where(p => p.Status == ProofOfLifeStatus.Active
                && p.NextPingDue <= reminderCutoffUtc
                && (p.LastReminderSentAt == null || p.LastReminderSentAt <= cooldownCutoffUtc))
            .OrderBy(p => p.NextPingDue)
            .Take(batchSize)
            .ToListAsync(ct);

    public Task<List<ProofOfLife>> GetDueForWarningAsync(DateTime now, int batchSize, CancellationToken ct = default)
        => _context.ProofOfLives
            .Include(p => p.User)
            .Where(p => p.Status == ProofOfLifeStatus.Active && p.NextPingDue <= now)
            .OrderBy(p => p.NextPingDue)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<List<ProofOfLife>> GetOverdueForTriggerAsync(DateTime now, int batchSize, CancellationToken ct = default)
    {
        var candidates = await _context.ProofOfLives.AsNoTracking()
            .Where(p => (p.Status == ProofOfLifeStatus.Active || p.Status == ProofOfLifeStatus.Warning)
                && p.NextPingDue <= now)
            .OrderBy(p => p.NextPingDue)
            .Select(p => new { p.CheckId, p.NextPingDue, p.GracePeriodDays })
            .ToListAsync(ct);

        var dueIds = candidates
            .Where(p => p.NextPingDue.AddDays(p.GracePeriodDays) <= now)
            .Take(batchSize)
            .Select(p => p.CheckId)
            .ToList();

        if (dueIds.Count == 0)
        {
            return [];
        }

        return await _context.ProofOfLives
            .Include(p => p.User)
            .Where(p => dueIds.Contains(p.CheckId))
            .OrderBy(p => p.NextPingDue)
            .ToListAsync(ct);
    }

    public Task<List<int>> GetOwnerIdsWithActiveVaultAndNoRowAsync(int batchSize, CancellationToken ct = default)
        => _context.DigitalVaults.AsNoTracking()
            .Where(v => v.Status == VaultStatus.Active
                && !_context.ProofOfLives.Any(p => p.UserId == v.OwnerId))
            .Select(v => v.OwnerId)
            .Distinct()
            .OrderBy(id => id)
            .Take(batchSize)
            .ToListAsync(ct);

    public void Add(ProofOfLife row) => _context.ProofOfLives.Add(row);
}
