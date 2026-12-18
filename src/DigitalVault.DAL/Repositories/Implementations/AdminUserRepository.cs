using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class AdminUserRepository : IAdminUserRepository
{
    private readonly AppDbContext _context;

    public AdminUserRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedRows<AdminUserRow>> ListUsersAsync(
        string? role, UserStatus? status, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.Users.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(role))
        {
            var trimmedRole = role.Trim();
            query = query.Where(u => u.Roles.Any(r => r.RoleName == trimmedRole));
        }

        if (status.HasValue)
        {
            query = query.Where(u => u.Status == status.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLike(search.Trim())}%";
            query = query.Where(u =>
                EF.Functions.ILike(u.FullName, pattern, "\\")
                || EF.Functions.ILike(u.Email, pattern, "\\"));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(u => u.CreatedAt)
            .ThenByDescending(u => u.UserId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(u => new AdminUserRow(
                u.UserId,
                u.FullName,
                u.Email,
                u.Phone,
                u.Status,
                u.CreatedAt,
                u.UpdatedAt,
                u.Roles.OrderBy(r => r.RoleId).Select(r => r.RoleName).ToList(),
                u.Authentication != null,
                u.TwoFactorAuths.Any(t => t.IsEnabled),
                u.ProfessionalProfile))
            .ToListAsync(ct);

        return new PagedRows<AdminUserRow>(items, total);
    }

    public Task<AdminUserRow?> GetUserDetailAsync(int userId, CancellationToken ct = default)
        => _context.Users.AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => new AdminUserRow(
                u.UserId,
                u.FullName,
                u.Email,
                u.Phone,
                u.Status,
                u.CreatedAt,
                u.UpdatedAt,
                u.Roles.OrderBy(r => r.RoleId).Select(r => r.RoleName).ToList(),
                u.Authentication != null,
                u.TwoFactorAuths.Any(t => t.IsEnabled),
                u.ProfessionalProfile))
            .FirstOrDefaultAsync(ct);

    public Task<User?> GetUserForAdminUpdateAsync(int userId, CancellationToken ct = default)
        => _context.Users
            .Include(u => u.Roles)
            .Include(u => u.Authentication)
            .Include(u => u.ProfessionalProfile)
            .FirstOrDefaultAsync(u => u.UserId == userId, ct);

    public async Task<IReadOnlyList<Role>> GetRolesByNamesAsync(IReadOnlyCollection<string> roleNames, CancellationToken ct = default)
        => await _context.Roles
            .Where(r => roleNames.Contains(r.RoleName))
            .OrderBy(r => r.RoleId)
            .ToListAsync(ct);

    public void AddUser(User user) => _context.Users.Add(user);

    public void AddProfessionalProfile(ProfessionalProfile profile) => _context.ProfessionalProfiles.Add(profile);

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
