using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class LoginChallengeRepository : ILoginChallengeRepository
{
    private readonly AppDbContext _context;

    public LoginChallengeRepository(AppDbContext context)
    {
        _context = context;
    }

    public void Add(LoginChallenge challenge) => _context.LoginChallenges.Add(challenge);

    public Task<LoginChallenge?> GetByHashAsync(string challengeHash, CancellationToken ct = default)
        => _context.LoginChallenges.FirstOrDefaultAsync(c => c.ChallengeHash == challengeHash, ct);

    public Task<List<LoginChallenge>> GetUnconsumedForUserAsync(int userId, CancellationToken ct = default)
        => _context.LoginChallenges.Where(c => c.UserId == userId && c.ConsumedAt == null).ToListAsync(ct);
}
