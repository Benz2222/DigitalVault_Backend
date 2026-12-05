using DigitalVault.BLL.DTOs.Conversation;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.SignalR;

namespace DigitalVault.API.Hubs;

internal sealed class SignalRHandoverNotifier : IHandoverRealtimeNotifier
{
    private readonly IHubContext<HandoverConversationHub> _hub;
    private readonly ILogger<SignalRHandoverNotifier> _logger;

    public SignalRHandoverNotifier(
        IHubContext<HandoverConversationHub> hub,
        ILogger<SignalRHandoverNotifier> logger)
    {
        _hub = hub;
        _logger = logger;
    }

    public Task NotifyMessageReceivedAsync(int caseId, ConversationMessageDto message, CancellationToken ct = default)
        => SendSafeAsync(caseId, "MessageReceived",
            () => _hub.Clients.Group(HandoverConversationHub.GroupName(caseId))
                .SendAsync("MessageReceived", caseId, message, ct), ct);

    public Task NotifyMessagesReadAsync(int caseId, int readerId, int markedCount, DateTime readAt, CancellationToken ct = default)
        => SendSafeAsync(caseId, "MessagesRead",
            () => _hub.Clients.Group(HandoverConversationHub.GroupName(caseId))
                .SendAsync("MessagesRead", caseId, new { readerId, markedCount, readAt }, ct), ct);

    public Task NotifyCaseStatusChangedAsync(int caseId, string status, Guid version, CancellationToken ct = default)
        => SendSafeAsync(caseId, "CaseStatusChanged",
            () => _hub.Clients.Group(HandoverConversationHub.GroupName(caseId))
                .SendAsync("CaseStatusChanged", caseId, new { status, version }, ct), ct);

    private async Task SendSafeAsync(int caseId, string eventName, Func<Task> send, CancellationToken ct)
    {
        try
        {
            await send();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Request was cancelled after database commit; ignore realtime push cancellation.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to push SignalR event {EventName} for handover case {CaseId}.", eventName, caseId);
        }
    }
}
