using DigitalVault.API.Authorization;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace DigitalVault.API.Hubs;

[Authorize(Policy = Policies.RequireHandoverConversation)]
public sealed class HandoverConversationHub : Hub
{
    private readonly IHandoverConversationService _conversations;

    public HandoverConversationHub(IHandoverConversationService conversations)
    {
        _conversations = conversations;
    }

    public static string GroupName(int caseId) => $"case-{caseId}";

    public async Task JoinCase(int caseId)
    {
        try
        {
            await _conversations.EnsureCanJoinConversationAsync(caseId, Context.ConnectionAborted);
        }
        catch (NotFoundException)
        {
            throw new HubException("NOT_FOUND");
        }
        catch (ForbiddenException)
        {
            throw new HubException("FORBIDDEN");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(caseId), Context.ConnectionAborted);
    }

    public Task LeaveCase(int caseId)
        => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(caseId), Context.ConnectionAborted);
}
