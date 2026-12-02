using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class RefreshTokenRepository : IRefreshTokenRepository
{
    private readonly AppDbContext _context;

    public RefreshTokenRepository(AppDbContext context)
    {
        _context = context;
    }

    public void Add(RefreshToken token) => _context.RefreshTokens.Add(token);

    public Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct = default)
        => _context.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);

    public Task<List<RefreshToken>> GetUnrevokedInFamilyAsync(Guid familyId, CancellationToken ct = default)
        => _context.RefreshTokens.Where(t => t.FamilyId == familyId && t.RevokedAt == null).ToListAsync(ct);

    public Task<List<RefreshToken>> GetUnrevokedInFamilyForUserAsync(Guid familyId, int userId, CancellationToken ct = default)
        => _context.RefreshTokens.Where(t => t.FamilyId == familyId && t.UserId == userId && t.RevokedAt == null).ToListAsync(ct);

    public Task<List<RefreshToken>> GetUnrevokedByUserAsync(int userId, CancellationToken ct = default)
        => _context.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync(ct);

    public async Task<IReadOnlyList<SessionRecord>> GetActiveSessionsAsync(int userId, DateTime now, CancellationToken ct = default)
    {
        var live = await _context.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > now)
            .Select(t => new { t.FamilyId, t.CreatedByIp, t.UserAgent, t.CreatedAt, t.ExpiresAt })
            .ToListAsync(ct);
        var families = live.Select(t => t.FamilyId).Distinct().ToList();
        var firstSeen = await _context.RefreshTokens.AsNoTracking()
            .Where(t => families.Contains(t.FamilyId))
            .GroupBy(t => t.FamilyId)
            .Select(g => new { FamilyId = g.Key, CreatedAt = g.Min(t => t.CreatedAt) })
            .ToDictionaryAsync(g => g.FamilyId, g => g.CreatedAt, ct);

        return live
            .Select(t => new SessionRecord(t.FamilyId, t.CreatedByIp, t.UserAgent,
                firstSeen.GetValueOrDefault(t.FamilyId, t.CreatedAt), t.CreatedAt, t.ExpiresAt))
            .OrderByDescending(x => x.LastUsedAt)
            .ToList();
    }
}
