using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Conversation;

namespace DigitalVault.BLL.Interfaces;

public interface IHandoverConversationService
{
    Task EnsureCanJoinConversationAsync(int caseId, CancellationToken ct = default);

    Task<PagedResult<ConversationMessageDto>> GetMessagesAsync(
        int caseId, int page, int pageSize, CancellationToken ct = default);

    Task<ConversationMessageDto> SendMessageAsync(
        int caseId, SendConversationMessageRequest request, CancellationToken ct = default);

    Task<MarkConversationReadResultDto> MarkReadAsync(
        int caseId, CancellationToken ct = default);
}
