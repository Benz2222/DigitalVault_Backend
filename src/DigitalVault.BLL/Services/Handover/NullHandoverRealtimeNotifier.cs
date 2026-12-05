using DigitalVault.BLL.DTOs.Conversation;
using DigitalVault.BLL.Interfaces;

namespace DigitalVault.BLL.Services.Handover;

internal sealed class NullHandoverRealtimeNotifier : IHandoverRealtimeNotifier
{
    public static readonly NullHandoverRealtimeNotifier Instance = new();

    public Task NotifyMessageReceivedAsync(int caseId, ConversationMessageDto message, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task NotifyMessagesReadAsync(int caseId, int readerId, int markedCount, DateTime readAt, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task NotifyCaseStatusChangedAsync(int caseId, string status, Guid version, CancellationToken ct = default)
        => Task.CompletedTask;
}
