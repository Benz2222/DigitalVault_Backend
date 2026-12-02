using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class ExternalLoginRepository : IExternalLoginRepository
{
    private readonly AppDbContext _context;

    public ExternalLoginRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<ExternalLogin?> GetBySubjectAsync(string provider, string providerSubject, CancellationToken ct = default)
        => _context.ExternalLogins.FirstOrDefaultAsync(l => l.Provider == provider && l.ProviderSubject == providerSubject, ct);

    public Task<ExternalLogin?> GetForUserAsync(int userId, string provider, CancellationToken ct = default)
        => _context.ExternalLogins.FirstOrDefaultAsync(l => l.UserId == userId && l.Provider == provider, ct);

    public void Add(ExternalLogin link) => _context.ExternalLogins.Add(link);
}
