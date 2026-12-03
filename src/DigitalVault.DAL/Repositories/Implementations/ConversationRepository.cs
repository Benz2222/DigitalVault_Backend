using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class ConversationRepository : IConversationRepository
{
    private readonly AppDbContext _context;

    public ConversationRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<Conversation?> GetByRequestIdAsync(int requestId, CancellationToken ct = default)
        => _context.Conversations
            .FirstOrDefaultAsync(c => c.RequestId == requestId, ct);

    public async Task<(IReadOnlyList<Message> Items, int TotalCount)> GetMessagesPagedAsync(
        int conversationId, int page, int pageSize, CancellationToken ct = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize;

        var query = _context.Messages
            .AsNoTracking()
            .Include(m => m.Sender)
            .Include(m => m.HandoverDocument)
            .Where(m => m.ConversationId == conversationId);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(m => m.SentAt)
            .ThenByDescending(m => m.MessageId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<List<Message>> GetUnreadFromOtherSenderAsync(
        int conversationId, int readerUserId, CancellationToken ct = default)
        => _context.Messages
            .Where(m => m.ConversationId == conversationId && m.SenderId != readerUserId && !m.IsRead)
            .ToListAsync(ct);

    public void AddConversation(Conversation conversation)
        => _context.Conversations.Add(conversation);

    public void AddMessage(Message message)
        => _context.Messages.Add(message);
}
