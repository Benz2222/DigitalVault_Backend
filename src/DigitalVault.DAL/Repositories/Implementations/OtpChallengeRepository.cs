using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class OtpChallengeRepository : IOtpChallengeRepository
{
    private readonly AppDbContext _context;

    public OtpChallengeRepository(AppDbContext context)
    {
        _context = context;
    }

    public void Add(OtpChallenge challenge) => _context.OtpChallenges.Add(challenge);

    public Task<OtpChallenge?> GetLatestAsync(int userId, OtpPurpose purpose, CancellationToken ct = default)
        => _context.OtpChallenges
            .Where(c => c.UserId == userId && c.Purpose == purpose)
            .OrderByDescending(c => c.OtpChallengeId)
            .FirstOrDefaultAsync(ct);

    public Task<OtpChallenge?> GetLatestUnconsumedAsync(int userId, OtpPurpose purpose, CancellationToken ct = default)
        => _context.OtpChallenges
            .Where(c => c.UserId == userId && c.Purpose == purpose && c.ConsumedAt == null)
            .OrderByDescending(c => c.OtpChallengeId)
            .FirstOrDefaultAsync(ct);

    public Task<List<OtpChallenge>> GetUnconsumedAsync(int userId, OtpPurpose purpose, CancellationToken ct = default)
        => _context.OtpChallenges
            .Where(c => c.UserId == userId && c.Purpose == purpose && c.ConsumedAt == null)
            .ToListAsync(ct);

    public Task<List<OtpChallenge>> GetAllUnconsumedForUserAsync(int userId, CancellationToken ct = default)
        => _context.OtpChallenges.Where(c => c.UserId == userId && c.ConsumedAt == null).ToListAsync(ct);
}
