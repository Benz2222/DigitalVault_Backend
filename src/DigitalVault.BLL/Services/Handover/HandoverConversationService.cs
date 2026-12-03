using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Conversation;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Mapping;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using DigitalVault.DAL.BlobStorage;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Handover;

public sealed class HandoverConversationService : IHandoverConversationService
{
    private const string DocumentEncryptionPurpose = "handover-document";
    private const string ReadOnlyConversationCode = "CONVERSATION_READ_ONLY";
    private const string ConversationViewedAuditAction = "Handover.MessagesViewed";
    private const string ConversationReadAuditAction = "Handover.MessagesRead";
    private const int MaxContentLength = 4000;

    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly IConversationRepository _conversations;
    private readonly ILegalVerificationRepository _legalVerifications;
    private readonly ICaseAccessService _caseAccess;
    private readonly IEncryptionService _encryption;
    private readonly IHandoverBlobStorage _fileStorage;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly StorageOptions _storageOptions;

    public HandoverConversationService(
        IHandoverRequestRepository handoverRequests,
        IConversationRepository conversations,
        ILegalVerificationRepository legalVerifications,
        ICaseAccessService caseAccess,
        IEncryptionService encryption,
        IHandoverBlobStorage fileStorage,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IClock clock,
        IOptions<StorageOptions> storageOptions)
    {
        _handoverRequests = handoverRequests;
        _conversations = conversations;
        _legalVerifications = legalVerifications;
        _caseAccess = caseAccess;
        _encryption = encryption;
        _fileStorage = fileStorage;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _clock = clock;
        _storageOptions = storageOptions.Value;
    }

    public async Task<PagedResult<ConversationMessageDto>> GetMessagesAsync(
        int caseId, int page, int pageSize, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        var handover = await _caseAccess.GetForConversationAsync(caseId, actorId, ConversationViewedAuditAction, ct);

        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize > 100 ? 100 : pageSize;

        var conversation = await _conversations.GetByRequestIdAsync(caseId, ct);
        if (conversation is null)
        {
            return new PagedResult<ConversationMessageDto>([], safePage, safeSize, 0);
        }

        var (items, totalCount) = await _conversations.GetMessagesPagedAsync(
            conversation.ConversationId, safePage, safeSize, ct);
        var dtos = items.Select(m => m.ToDto(handover)).ToList();
        return new PagedResult<ConversationMessageDto>(dtos, safePage, safeSize, totalCount);
    }

    public async Task<ConversationMessageDto> SendMessageAsync(
        int caseId, SendConversationMessageRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();

        var preCheck = await _caseAccess.GetForConversationAsync(caseId, actorId, AuditActions.HandoverMessageSent, ct);
        EnsureWritable(preCheck.Status);

        if (request.Content is not null && request.Content.Contains('\0'))
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["content"] = ["The value contains characters that are not allowed."] });
        }

        var trimmedContent = string.IsNullOrWhiteSpace(request.Content) ? null : request.Content.Trim();
        if (trimmedContent is not null && trimmedContent.Length > MaxContentLength)
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["content"] = [$"Message content must not exceed {MaxContentLength} characters."] });
        }

        var hasFile = request.FileContent is not null;
        if (trimmedContent is null && !hasFile)
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["message"] = ["Message content or a file attachment is required."] });
        }

        ValidatedFile? validatedFile = null;
        string? storageKey = null;
        if (hasFile)
        {
            validatedFile = await FileValidationRules.ValidateAndReadAsync(
                request.FileContent!,
                request.FileName,
                request.ContentType,
                request.FileLength ?? 0,
                _storageOptions.MaxFileSizeBytes,
                ct);

            var encryptedBytes = _encryption.Encrypt(validatedFile.Content, actorId, DocumentEncryptionPurpose);
            storageKey = $"handover/{caseId}/{Guid.NewGuid():N}.bin";

            await using var cipherStream = new MemoryStream(encryptedBytes, writable: false);
            await _fileStorage.SaveAsync(storageKey, cipherStream, ct);
        }

        try
        {
            var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
            {
                var now = _clock.UtcNow;
                var handover = await _caseAccess.GetForConversationAsync(caseId, actorId, AuditActions.HandoverMessageSent, token);
                EnsureWritable(handover.Status);

                HandoverDocument? doc = null;
                if (validatedFile is not null && storageKey is not null)
                {
                    var maxRound = await _legalVerifications.GetMaxRoundAsync(caseId, token);
                    doc = new HandoverDocument
                    {
                        RequestId = caseId,
                        DocumentType = HandoverDocumentType.SupportingEvidence,
                        Status = HandoverDocumentStatus.Active,
                        FileName = TextUtil.Truncate(validatedFile.SafeFileName, 255),
                        FileType = validatedFile.ContentType,
                        StoragePath = storageKey,
                        IsEncrypted = true,
                        Sha256 = validatedFile.Sha256Hex,
                        SizeBytes = validatedFile.SizeBytes,
                        ReviewRound = maxRound + 1,
                        UploadedBy = actorId,
                    };

                    _handoverRequests.AddDocument(doc);
                    await _tx.SaveChangesAsync(token);
                }

                var conversation = await _conversations.GetByRequestIdAsync(caseId, token);
                if (conversation is null)
                {
                    conversation = new Conversation
                    {
                        RequestId = caseId,
                        Title = TextUtil.Truncate($"Case {handover.CaseNumber}", 100),
                        Type = ConversationType.HandoverReview,
                    };

                    _conversations.AddConversation(conversation);
                    await _tx.SaveChangesAsync(token);
                }

                var messageType = (trimmedContent is not null, doc is not null) switch
                {
                    (true, true) => MessageType.TextWithAttachment,
                    (false, true) => MessageType.Attachment,
                    (true, false) => MessageType.Text,
                    _ => throw new InvalidOperationException("Unreachable message type state."),
                };

                var message = new Message
                {
                    ConversationId = conversation.ConversationId,
                    SenderId = actorId,
                    Content = trimmedContent,
                    MessageType = messageType,
                    HandoverDocumentId = doc?.HandoverDocumentId,
                    SentAt = now,
                    IsRead = false,
                    ReadAt = null,
                };

                _conversations.AddMessage(message);
                await _tx.SaveChangesAsync(token);

                _audit.Record(
                    AuditActions.HandoverMessageSent,
                    actorId,
                    AuditResults.Success,
                    "HandoverRequest",
                    caseId);

                if (doc is not null)
                {
                    _audit.Record(
                        AuditActions.HandoverDocumentUploaded,
                        actorId,
                        AuditResults.Success,
                        "HandoverDocument",
                        doc.HandoverDocumentId);
                }

                var emails = NotifyCounterpart(handover, actorId, doc is not null);

                var dto = new ConversationMessageDto(
                    message.MessageId,
                    actorId,
                    ConversationMapping.ResolveSenderName(actorId, message.Sender, handover),
                    ConversationMapping.ResolveSenderRole(actorId, message.Sender, handover),
                    message.Content,
                    message.MessageType.ToString(),
                    doc?.ToAttachmentDto(),
                    message.SentAt,
                    message.IsRead,
                    message.ReadAt);

                return (Dto: dto, Emails: emails);
            }, IsolationLevel.Serializable, ct));

            foreach (var email in outcome.Emails)
            {
                _emailDispatcher.Enqueue(email);
            }

            return outcome.Dto;
        }
        catch
        {
            if (storageKey is not null)
            {
                await _fileStorage.TryDeleteAsync(storageKey, CancellationToken.None);
            }

            throw;
        }
    }

    public async Task<MarkConversationReadResultDto> MarkReadAsync(int caseId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        await _caseAccess.GetForConversationAsync(caseId, actorId, ConversationReadAuditAction, ct);

        return await _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var conversation = await _conversations.GetByRequestIdAsync(caseId, token);
            if (conversation is null)
            {
                return new MarkConversationReadResultDto(0, now);
            }

            var unread = await _conversations.GetUnreadFromOtherSenderAsync(conversation.ConversationId, actorId, token);
            foreach (var message in unread)
            {
                message.IsRead = true;
                message.ReadAt = now;
            }

            return new MarkConversationReadResultDto(unread.Count, now);
        }, IsolationLevel.ReadCommitted, ct);
    }

    private List<EmailMessage> NotifyCounterpart(HandoverRequest handover, int actorId, bool hasAttachment)
    {
        var emails = new List<EmailMessage>();
        int? recipientUserId = null;
        string? recipientEmail = null;
        var isExecutorSender = handover.ExecutorId == actorId;

        if (isExecutorSender)
        {
            var latestVerification = handover.LegalVerifications
                .OrderByDescending(v => v.Round)
                .FirstOrDefault();
            if (latestVerification is not null && latestVerification.VerifierId != actorId)
            {
                recipientUserId = latestVerification.VerifierId;
                recipientEmail = latestVerification.Verifier?.Email;
            }
        }
        else if (handover.ExecutorId.HasValue)
        {
            recipientUserId = handover.ExecutorId.Value;
            recipientEmail = handover.Executor?.Email;
        }

        if (recipientUserId.HasValue)
        {
            var senderLabel = isExecutorSender ? "executor" : "legal verifier";
            var messageText = hasAttachment
                ? $"The {senderLabel} sent a new message with an attachment on handover case {handover.CaseNumber}."
                : $"The {senderLabel} sent a new message on handover case {handover.CaseNumber}.";

            _notifications.AddInApp(
                recipientUserId.Value,
                "HandoverMessageReceived",
                $"New message on case {handover.CaseNumber}",
                messageText,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(recipientEmail))
            {
                emails.Add(_notifications.CreateEmail(
                    recipientEmail,
                    $"New message on handover case {handover.CaseNumber}",
                    messageText));
            }
        }

        return emails;
    }

    private static void EnsureWritable(HandoverRequestStatus status)
    {
        if (StatusSets.TerminalHandoverRequest.Contains(status))
        {
            throw new ConflictException(
                "This handover conversation is read-only because the case has reached a terminal status.",
                ReadOnlyConversationCode);
        }
    }

    private int RequireUserId()
        => _currentUser.UserId ?? throw new ForbiddenException("Authenticated user context is missing.");
}
