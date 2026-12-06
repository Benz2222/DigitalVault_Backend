using DigitalVault.BLL.DTOs.Conversation;

namespace DigitalVault.BLL.Interfaces;

public interface IHandoverRealtimeNotifier
{
    Task NotifyMessageReceivedAsync(int caseId, ConversationMessageDto message, CancellationToken ct = default);

    Task NotifyMessagesReadAsync(int caseId, int readerId, int markedCount, DateTime readAt, CancellationToken ct = default);

    Task NotifyCaseStatusChangedAsync(int caseId, string status, Guid version, CancellationToken ct = default);
}
