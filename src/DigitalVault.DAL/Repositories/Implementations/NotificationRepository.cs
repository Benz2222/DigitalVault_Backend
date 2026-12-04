using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class NotificationRepository : INotificationRepository
{
    private readonly AppDbContext _context;

    public NotificationRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<(IReadOnlyList<Notification> Items, int TotalCount)> ListForUserAsync(
        int userId, bool? isRead, int page, int pageSize, CancellationToken ct = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize;

        var query = _context.Notifications.AsNoTracking()
            .Where(n => n.UserId == userId);

        if (isRead.HasValue)
        {
            query = query.Where(n => n.IsRead == isRead.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.NotificationId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<int> CountUnreadAsync(int userId, CancellationToken ct = default)
        => _context.Notifications.AsNoTracking().CountAsync(n => n.UserId == userId && !n.IsRead, ct);

    public Task<Notification?> GetByIdForUserAsync(int notificationId, int userId, CancellationToken ct = default)
        => _context.Notifications.FirstOrDefaultAsync(n => n.NotificationId == notificationId && n.UserId == userId, ct);

    public Task<List<Notification>> GetUnreadByUserAsync(int userId, CancellationToken ct = default)
        => _context.Notifications.Where(n => n.UserId == userId && !n.IsRead).ToListAsync(ct);

    public async Task<IReadOnlyList<int>> GetActiveUserIdsByRoleAsync(string roleName, CancellationToken ct = default)
        => await _context.Users.AsNoTracking()
            .Where(u => u.Status == UserStatus.Active && u.Roles.Any(r => r.RoleName == roleName))
            .OrderBy(u => u.UserId)
            .Select(u => u.UserId)
            .ToListAsync(ct);

    public void Add(Notification notification) => _context.Notifications.Add(notification);

    public void AddRange(IEnumerable<Notification> notifications) => _context.Notifications.AddRange(notifications);
}
