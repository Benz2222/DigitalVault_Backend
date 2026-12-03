using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface IConversationRepository
{
    Task<Conversation?> GetByRequestIdAsync(int requestId, CancellationToken ct = default);

    Task<(IReadOnlyList<Message> Items, int TotalCount)> GetMessagesPagedAsync(
        int conversationId, int page, int pageSize, CancellationToken ct = default);

    Task<List<Message>> GetUnreadFromOtherSenderAsync(
        int conversationId, int readerUserId, CancellationToken ct = default);

    void AddConversation(Conversation conversation);

    void AddMessage(Message message);
}
