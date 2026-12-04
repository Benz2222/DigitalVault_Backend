using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface INotificationRepository
{
    Task<(IReadOnlyList<Notification> Items, int TotalCount)> ListForUserAsync(
        int userId, bool? isRead, int page, int pageSize, CancellationToken ct = default);

    Task<int> CountUnreadAsync(int userId, CancellationToken ct = default);

    Task<Notification?> GetByIdForUserAsync(int notificationId, int userId, CancellationToken ct = default);

    Task<List<Notification>> GetUnreadByUserAsync(int userId, CancellationToken ct = default);

    Task<IReadOnlyList<int>> GetActiveUserIdsByRoleAsync(string roleName, CancellationToken ct = default);

    void Add(Notification notification);

    void AddRange(IEnumerable<Notification> notifications);
}
