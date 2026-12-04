namespace DigitalVault.BLL.DTOs.Conversation;

public sealed record ConversationAttachmentDto(
    int DocumentId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Sha256);

public sealed record ConversationMessageDto(
    long MessageId,
    int SenderId,
    string SenderName,
    string SenderRole,
    string? Content,
    string MessageType,
    ConversationAttachmentDto? Attachment,
    DateTime SentAt,
    bool IsRead,
    DateTime? ReadAt);

public sealed record SendConversationMessageRequest(
    string? Content,
    Stream? FileContent = null,
    string? FileName = null,
    string? ContentType = null,
    long? FileLength = null);

public sealed record MarkConversationReadResultDto(
    int MarkedCount,
    DateTime ReadAt);
