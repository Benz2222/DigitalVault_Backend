using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Conversation;
using DigitalVault.DAL.Entities;

namespace DigitalVault.BLL.Mapping;

internal static class ConversationMapping
{
    public static ConversationAttachmentDto ToAttachmentDto(this HandoverDocument document)
        => new(
            document.HandoverDocumentId,
            document.FileName,
            document.FileType,
            document.SizeBytes,
            document.Sha256);

    public static ConversationMessageDto ToDto(this Message message, HandoverRequest handover)
    {
        var senderRole = ResolveSenderRole(message.SenderId, message.Sender, handover);
        var senderName = ResolveSenderName(message.SenderId, message.Sender, handover);

        return new ConversationMessageDto(
            message.MessageId,
            message.SenderId,
            senderName,
            senderRole,
            message.Content,
            message.MessageType.ToString(),
            message.HandoverDocument?.ToAttachmentDto(),
            message.SentAt,
            message.IsRead,
            message.ReadAt);
    }

    public static string ResolveSenderRole(int senderId, User? sender, HandoverRequest handover)
    {
        if (handover.ExecutorId == senderId)
        {
            return RoleNames.Executor;
        }

        if (handover.LegalVerifications.Any(v => v.VerifierId == senderId))
        {
            return RoleNames.LegalVerifier;
        }

        var roleFromUser = sender?.Roles.FirstOrDefault(r =>
            r.RoleName is RoleNames.Executor or RoleNames.LegalVerifier)?.RoleName;
        return roleFromUser ?? RoleNames.Executor;
    }

    public static string ResolveSenderName(int senderId, User? sender, HandoverRequest handover)
    {
        if (sender is not null && !string.IsNullOrWhiteSpace(sender.FullName))
        {
            return sender.FullName;
        }

        if (handover.ExecutorId == senderId
            && handover.Executor is not null
            && !string.IsNullOrWhiteSpace(handover.Executor.FullName))
        {
            return handover.Executor.FullName;
        }

        var verifierName = handover.LegalVerifications
            .OrderByDescending(v => v.Round)
            .FirstOrDefault(v => v.VerifierId == senderId)?
            .Verifier?.FullName;

        return verifierName ?? string.Empty;
    }
}
