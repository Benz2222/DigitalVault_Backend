using DigitalVault.BLL.Interfaces;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Creates in-app notifications in the caller's transaction and builds email payloads to dispatch after commit.</summary>
public interface INotificationService
{
    void AddInApp(
        int userId,
        string type,
        string title,
        string message,
        string? relatedEntityType = null,
        int? relatedEntityId = null);

    void AddInAppMany(
        IEnumerable<int> userIds,
        string type,
        string title,
        string message,
        string? relatedEntityType = null,
        int? relatedEntityId = null);

    EmailMessage CreateEmail(string toAddress, string subject, string textBody);

    EmailMessage AddInAppWithEmail(
        int userId,
        string toAddress,
        string type,
        string title,
        string message,
        string emailSubject,
        string emailBody,
        string? relatedEntityType = null,
        int? relatedEntityId = null);
}
