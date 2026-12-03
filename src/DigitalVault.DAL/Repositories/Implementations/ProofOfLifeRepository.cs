using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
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

    public void Add(ProofOfLife row) => _context.ProofOfLives.Add(row);
}
