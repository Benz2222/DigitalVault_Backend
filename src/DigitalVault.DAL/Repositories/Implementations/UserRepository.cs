using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class UserRepository : IUserRepository
{
    private readonly AppDbContext _context;

    public UserRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken ct = default)
        => _context.Users.AnyAsync(u => u.Email == normalizedEmail, ct);

    public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken ct = default)
        => _context.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail, ct);

    public Task<User?> GetByEmailForLoginAsync(string normalizedEmail, CancellationToken ct = default)
        => _context.Users
            .Include(u => u.Authentication)
            .Include(u => u.Roles)
            .Include(u => u.ProfessionalProfile)
            .FirstOrDefaultAsync(u => u.Email == normalizedEmail, ct);

    public Task<User?> GetByEmailWithRolesAsync(string normalizedEmail, CancellationToken ct = default)
        => _context.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.Email == normalizedEmail, ct);

    public Task<User?> GetByIdWithRolesAsync(int userId, CancellationToken ct = default)
        => _context.Users.AsNoTracking()
            .Include(u => u.Roles)
            .FirstOrDefaultAsync(u => u.UserId == userId, ct);

    public Task<UserCredentials?> GetCredentialsByEmailAsync(string normalizedEmail, CancellationToken ct = default)
        => _context.Users.AsNoTracking()
            .Where(u => u.Email == normalizedEmail && u.Authentication != null)
            .Select(u => new UserCredentials(u.UserId, u.Authentication!.PasswordHash))
            .FirstOrDefaultAsync(ct);

    public async Task<UserAuthSnapshot?> GetAuthSnapshotAsync(int userId, Guid sessionId, DateTime now, CancellationToken ct = default)
    {
        var row = await _context.Users.AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => new
            {
                u.UserId,
                u.Status,
                u.SecurityStamp,
                Roles = u.Roles.Select(r => r.RoleName).ToList(),
                SessionLive = u.RefreshTokens.Any(t => t.FamilyId == sessionId && t.RevokedAt == null && t.ExpiresAt > now),
            })
            .FirstOrDefaultAsync(ct);
        return row is null ? null : new UserAuthSnapshot(row.UserId, row.Status, row.SecurityStamp, row.Roles, row.SessionLive);
    }

    public Task<bool> HasEnabledTwoFactorAsync(int userId, CancellationToken ct = default)
        => _context.TwoFactorAuths.AsNoTracking().AnyAsync(t => t.UserId == userId && t.IsEnabled, ct);

    public Task<UserCredentials?> GetCredentialsByIdAsync(int userId, CancellationToken ct = default)
        => _context.Users.AsNoTracking()
            .Where(u => u.UserId == userId && u.Authentication != null)
            .Select(u => new UserCredentials(u.UserId, u.Authentication!.PasswordHash))
            .FirstOrDefaultAsync(ct);

    public Task<User?> GetByIdForUpdateAsync(int userId, CancellationToken ct = default)
        => _context.Users
            .Include(u => u.Authentication)
            .Include(u => u.Roles)
            .FirstOrDefaultAsync(u => u.UserId == userId, ct);

    public void RemoveAuthentication(Authentication authentication) => _context.Authentications.Remove(authentication);

    public Task<Role?> GetRoleByNameAsync(string roleName, CancellationToken ct = default)
        => _context.Roles.FirstOrDefaultAsync(r => r.RoleName == roleName, ct);

    public void Add(User user) => _context.Users.Add(user);
}
