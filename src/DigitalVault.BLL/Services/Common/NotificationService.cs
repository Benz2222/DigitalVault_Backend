using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Common;

public sealed class NotificationService : INotificationService
{
    private readonly INotificationRepository _repository;

    public NotificationService(INotificationRepository repository)
    {
        _repository = repository;
    }

    public void AddInApp(
        int userId,
        string type,
        string title,
        string message,
        string? relatedEntityType = null,
        int? relatedEntityId = null)
    {
        _repository.Add(new Notification
        {
            UserId = userId,
            Type = TextUtil.Truncate(type, 50),
            Title = TextUtil.Truncate(title, 150),
            Message = message,
            RelatedEntityType = TextUtil.TruncateOrNull(relatedEntityType, 50),
            RelatedEntityId = relatedEntityId,
            IsRead = false,
        });
    }

    public void AddInAppMany(
        IEnumerable<int> userIds,
        string type,
        string title,
        string message,
        string? relatedEntityType = null,
        int? relatedEntityId = null)
    {
        var notifications = userIds.Distinct().Select(uid => new Notification
        {
            UserId = uid,
            Type = TextUtil.Truncate(type, 50),
            Title = TextUtil.Truncate(title, 150),
            Message = message,
            RelatedEntityType = TextUtil.TruncateOrNull(relatedEntityType, 50),
            RelatedEntityId = relatedEntityId,
            IsRead = false,
        });

        _repository.AddRange(notifications);
    }

    public EmailMessage CreateEmail(string toAddress, string subject, string textBody)
        => new(toAddress, subject, textBody);

    public EmailMessage AddInAppWithEmail(
        int userId,
        string toAddress,
        string type,
        string title,
        string message,
        string emailSubject,
        string emailBody,
        string? relatedEntityType = null,
        int? relatedEntityId = null)
    {
        AddInApp(userId, type, title, message, relatedEntityType, relatedEntityId);
        return CreateEmail(toAddress, emailSubject, emailBody);
    }
}
