using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Common;

/// <summary>Reads and marks the caller's own in-app notifications (writing them stays in <see cref="NotificationService"/>).</summary>
public sealed class NotificationQueryService : INotificationQueryService
{
    private readonly INotificationRepository _repository;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;

    public NotificationQueryService(INotificationRepository repository, ITransactionManager tx, ICurrentUser currentUser)
    {
        _repository = repository;
        _tx = tx;
        _currentUser = currentUser;
    }

    public async Task<PagedResult<NotificationDto>> ListAsync(bool? isRead, int page, int pageSize, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        PagingRules.Validate(page, pageSize);
        var (items, total) = await _repository.ListForUserAsync(userId, isRead, page, pageSize, ct);
        return new PagedResult<NotificationDto>(
            items.Select(n => new NotificationDto(n.NotificationId, n.Type, n.Title, n.Message, n.RelatedEntityType,
                n.RelatedEntityId, n.IsRead, n.CreatedAt)).ToList(),
            page, pageSize, total);
    }

    public async Task<UnreadCountDto> GetUnreadCountAsync(CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        return new UnreadCountDto(await _repository.CountUnreadAsync(userId, ct));
    }

    public async Task MarkReadAsync(int notificationId, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        await _tx.ExecuteAsync(async token =>
        {
            var notification = await _repository.GetByIdForUserAsync(notificationId, userId, token) ?? throw new NotFoundException();
            notification.IsRead = true;
        }, ct: ct);
    }

    public async Task MarkAllReadAsync(CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        await _tx.ExecuteAsync(async token =>
        {
            foreach (var notification in await _repository.GetUnreadByUserAsync(userId, token))
            {
                notification.IsRead = true;
            }
        }, ct: ct);
    }
}
