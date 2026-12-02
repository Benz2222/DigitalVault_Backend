using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class TwoFactorRepository : ITwoFactorRepository
{
    private readonly AppDbContext _context;

    public TwoFactorRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<TwoFactorAuth?> GetEnabledAsync(int userId, CancellationToken ct = default)
        => _context.TwoFactorAuths.FirstOrDefaultAsync(t => t.UserId == userId && t.IsEnabled, ct);

    public Task<TwoFactorAuth?> GetAsync(int userId, TwoFactorMethod method, CancellationToken ct = default)
        => _context.TwoFactorAuths.FirstOrDefaultAsync(t => t.UserId == userId && t.Method == method, ct);

    public Task<List<TwoFactorAuth>> GetAllAsync(int userId, CancellationToken ct = default)
        => _context.TwoFactorAuths.Where(t => t.UserId == userId).ToListAsync(ct);

    public void Add(TwoFactorAuth entry) => _context.TwoFactorAuths.Add(entry);

    public void RemoveRange(IEnumerable<TwoFactorAuth> entries) => _context.TwoFactorAuths.RemoveRange(entries);

    public Task<TwoFactorRecoveryCode?> GetUnusedRecoveryCodeAsync(int userId, string codeHash, CancellationToken ct = default)
        => _context.TwoFactorRecoveryCodes.FirstOrDefaultAsync(c => c.UserId == userId && c.CodeHash == codeHash && c.UsedAt == null, ct);

    public Task<int> CountUnusedRecoveryCodesAsync(int userId, CancellationToken ct = default)
        => _context.TwoFactorRecoveryCodes.AsNoTracking().CountAsync(c => c.UserId == userId && c.UsedAt == null, ct);

    public Task<List<TwoFactorRecoveryCode>> GetRecoveryCodesAsync(int userId, CancellationToken ct = default)
        => _context.TwoFactorRecoveryCodes.Where(c => c.UserId == userId).ToListAsync(ct);

    public void AddRecoveryCode(TwoFactorRecoveryCode code) => _context.TwoFactorRecoveryCodes.Add(code);

    public void RemoveRecoveryCodes(IEnumerable<TwoFactorRecoveryCode> codes) => _context.TwoFactorRecoveryCodes.RemoveRange(codes);
}
