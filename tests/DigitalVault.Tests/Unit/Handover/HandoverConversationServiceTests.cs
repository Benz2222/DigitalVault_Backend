using System.Text;
using DigitalVault.BLL.Access;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Conversation;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.BlobStorage;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class HandoverConversationServiceTests
{
    private sealed class InMemoryFileStorage : IHandoverBlobStorage
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
        public List<string> DeletedKeys { get; } = [];

        public async Task SaveAsync(string storageKey, Stream encryptedContent, CancellationToken ct = default)
        {
            using var ms = new MemoryStream();
            await encryptedContent.CopyToAsync(ms, ct);
            Files[storageKey] = ms.ToArray();
        }

        public Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct = default)
        {
            if (!Files.TryGetValue(storageKey, out var bytes))
            {
                throw new FileNotFoundException("Not found", storageKey);
            }

            Stream stream = new MemoryStream(bytes, writable: false);
            return Task.FromResult(stream);
        }

        public Task<bool> TryDeleteAsync(string storageKey, CancellationToken ct = default)
        {
            DeletedKeys.Add(storageKey);
            return Task.FromResult(Files.Remove(storageKey));
        }

        public Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default)
            => Task.FromResult(Files.ContainsKey(storageKey));
    }

    private static (
        HandoverConversationService Sut,
        FakeHandoverRequestRepository Handovers,
        FakeConversationRepository Conversations,
        FakeExecutorAssignmentRepository Assignments,
        FakeLegalVerificationRepository Verifications,
        FakeNotificationRepository NotifRepo,
        FakeAuditService Audit,
        FakeTransactionManager Tx,
        FakeEmailDispatcher Emails,
        FakeCurrentUser CurrentUser,
        FakeClock Clock,
        InMemoryFileStorage Storage,
        EncryptionService Encryption)
        CreateSut(int currentUserId = 20, IReadOnlyCollection<string>? roles = null)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser
        {
            UserId = currentUserId,
            Roles = roles ?? [RoleNames.Executor],
        };
        var handovers = new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount);
        var conversations = new FakeConversationRepository(() => handovers.Documents);
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var verifications = new FakeLegalVerificationRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();
        var storage = new InMemoryFileStorage();

        var kek = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        var encryption = new EncryptionService(Options.Create(new EncryptionOptions
        {
            CurrentKekVersion = 1,
            Keks = new Dictionary<string, string> { ["1"] = kek },
        }));

        var storageOptions = Options.Create(new StorageOptions
        {
            RootPath = Path.GetTempPath(),
            MaxFileSizeBytes = 10 * 1024 * 1024,
        });

        var caseAccess = new CaseAccessService(handovers, assignments, audit, tx);

        var sut = new HandoverConversationService(
            handovers,
            conversations,
            verifications,
            caseAccess,
            encryption,
            storage,
            notifications,
            audit,
            tx,
            emails,
            currentUser,
            clock,
            storageOptions);

        return (sut, handovers, conversations, assignments, verifications, notifRepo, audit, tx, emails, currentUser, clock, storage, encryption);
    }

    private static HandoverRequest SeedCaseWithExecutorAndVerifier(
        FakeHandoverRequestRepository handovers,
        FakeExecutorAssignmentRepository assignments,
        FakeLegalVerificationRepository verifications,
        HandoverRequestStatus status = HandoverRequestStatus.Pending_Legal,
        ExecutorAssignmentStatus assignmentStatus = ExecutorAssignmentStatus.Active,
        int ownerId = 10,
        int executorId = 20,
        int verifierId = 30)
    {
        var owner = new User { UserId = ownerId, FullName = "Owner One", Email = "owner@test.dev", Status = UserStatus.Active };
        var executor = new User { UserId = executorId, FullName = "Exec One", Email = "exec@test.dev", Status = UserStatus.Active };
        var verifier = new User { UserId = verifierId, FullName = "Verifier One", Email = "verifier@test.dev", Status = UserStatus.Active };

        var vault = new Vault
        {
            VaultId = 1,
            OwnerId = ownerId,
            Owner = owner,
            VaultName = "Primary Vault",
            Status = VaultStatus.UnderHandover,
        };

        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 1,
            VaultId = vault.VaultId,
            Vault = vault,
            ExecutorId = executorId,
            Executor = executor,
            Status = assignmentStatus,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
        });

        var verification = new LegalVerification
        {
            VerificationId = 1,
            RequestId = 1,
            VerifierId = verifierId,
            Verifier = verifier,
            Round = 1,
            Status = LegalVerificationStatus.Pending,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            CandidatePoolSize = 2,
            SubmittedAt = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc),
        };
        verifications.Verifications.Add(verification);

        var request = new HandoverRequest
        {
            RequestId = 1,
            VaultId = vault.VaultId,
            Vault = vault,
            ExecutorId = executorId,
            Executor = executor,
            CaseNumber = "HC-2026-ABCDEF",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = status,
            InitiatedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc),
            LegalVerifications = [verification],
        };
        handovers.Requests.Add(request);
        return request;
    }

    private static byte[] CreateSamplePdfBytes()
        => Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n");

    [Fact]
    public async Task SendMessage_TextByExecutor_CreatesConversationAndMessage_AuditsAndNotifiesVerifier()
    {
        var (sut, handovers, conversations, assignments, verifications, notifRepo, audit, _, emails, _, clock, _, _) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);

        SeedCaseWithExecutorAndVerifier(handovers, assignments, verifications);

        var result = await sut.SendMessageAsync(1, new SendConversationMessageRequest("  Please check page 2.  "));

        Assert.Equal(1, result.MessageId);
        Assert.Equal(20, result.SenderId);
        Assert.Equal("Exec One", result.SenderName);
        Assert.Equal(RoleNames.Executor, result.SenderRole);
        Assert.Equal("Please check page 2.", result.Content);
        Assert.Equal(nameof(MessageType.Text), result.MessageType);
        Assert.Null(result.Attachment);
        Assert.Equal(clock.UtcNow, result.SentAt);
        Assert.False(result.IsRead);
        Assert.Null(result.ReadAt);

        var conv = Assert.Single(conversations.Conversations);
        Assert.Equal(1, conv.RequestId);
        Assert.Equal(ConversationType.HandoverReview, conv.Type);

        var msg = Assert.Single(conversations.Messages);
        Assert.Equal(MessageType.Text, msg.MessageType);
        Assert.Null(msg.HandoverDocumentId);

        Assert.Contains(audit.Entries, e =>
            e.Action == AuditActions.HandoverMessageSent
            && e.UserId == 20
            && e.Result == AuditResults.Success
            && e.EntityType == "HandoverRequest"
            && e.EntityId == 1);

        var notif = Assert.Single(notifRepo.Items);
        Assert.Equal(30, notif.UserId);
        Assert.Equal("HandoverMessageReceived", notif.Type);

        var email = Assert.Single(emails.Enqueued);
        Assert.Equal("verifier@test.dev", email.ToAddress);
    }

    [Fact]
    public async Task SendMessage_WithAttachmentByVerifier_EncryptsStoresDocument_AuditsAndNotifiesExecutor()
    {
        var (sut, handovers, conversations, assignments, verifications, notifRepo, audit, _, emails, _, _, storage, encryption) =
            CreateSut(currentUserId: 30, roles: [RoleNames.LegalVerifier]);

        SeedCaseWithExecutorAndVerifier(handovers, assignments, verifications);
        var pdfBytes = CreateSamplePdfBytes();
        await using var stream = new MemoryStream(pdfBytes);

        var result = await sut.SendMessageAsync(1, new SendConversationMessageRequest(
            null,
            stream,
            "evidence.pdf",
            "application/pdf",
            pdfBytes.Length));

        Assert.Equal(30, result.SenderId);
        Assert.Equal("Verifier One", result.SenderName);
        Assert.Equal(RoleNames.LegalVerifier, result.SenderRole);
        Assert.Null(result.Content);
        Assert.Equal(nameof(MessageType.Attachment), result.MessageType);
        Assert.NotNull(result.Attachment);
        Assert.Equal("evidence.pdf", result.Attachment!.FileName);
        Assert.Equal("application/pdf", result.Attachment.ContentType);
        Assert.Equal(pdfBytes.LongLength, result.Attachment.SizeBytes);
        Assert.Equal(FileValidationRules.ComputeSha256Hex(pdfBytes), result.Attachment.Sha256);

        var doc = Assert.Single(handovers.Documents);
        Assert.Equal(HandoverDocumentType.SupportingEvidence, doc.DocumentType);
        Assert.Equal(HandoverDocumentStatus.Active, doc.Status);
        Assert.Equal(2, doc.ReviewRound);
        Assert.Equal(30, doc.UploadedBy);
        Assert.True(doc.IsEncrypted);

        Assert.True(storage.Files.TryGetValue(doc.StoragePath, out var encryptedBlob));
        var decrypted = encryption.Decrypt(encryptedBlob!, 30, "handover-document");
        Assert.Equal(pdfBytes, decrypted);

        var msg = Assert.Single(conversations.Messages);
        Assert.Equal(MessageType.Attachment, msg.MessageType);
        Assert.Equal(doc.HandoverDocumentId, msg.HandoverDocumentId);

        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverMessageSent && e.Result == AuditResults.Success);
        Assert.Contains(audit.Entries, e =>
            e.Action == AuditActions.HandoverDocumentUploaded
            && e.Result == AuditResults.Success
            && e.EntityType == "HandoverDocument"
            && e.EntityId == doc.HandoverDocumentId);

        var notif = Assert.Single(notifRepo.Items);
        Assert.Equal(20, notif.UserId);
        var email = Assert.Single(emails.Enqueued);
        Assert.Equal("exec@test.dev", email.ToAddress);
    }

    [Fact]
    public async Task SendMessage_TextWithAttachment_SetsTextWithAttachmentType()
    {
        var (sut, handovers, _, assignments, verifications, _, _, _, _, _, _, _, _) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);

        SeedCaseWithExecutorAndVerifier(handovers, assignments, verifications);
        var pdfBytes = CreateSamplePdfBytes();
        await using var stream = new MemoryStream(pdfBytes);

        var result = await sut.SendMessageAsync(1, new SendConversationMessageRequest(
            "Attached the missing page.",
            stream,
            "supplement.pdf",
            "application/pdf",
            pdfBytes.Length));

        Assert.Equal(nameof(MessageType.TextWithAttachment), result.MessageType);
        Assert.Equal("Attached the missing page.", result.Content);
        Assert.NotNull(result.Attachment);
    }

    [Fact]
    public async Task SendMessage_WhenDbSaveFailsAfterUpload_CleansUpBlobAndDoesNotEnqueueEmail()
    {
        var (sut, handovers, _, assignments, verifications, _, _, tx, emails, _, _, storage, _) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);

        SeedCaseWithExecutorAndVerifier(handovers, assignments, verifications);
        tx.OnSaveChanges = () => throw new DataStoreException();

        var pdfBytes = CreateSamplePdfBytes();
        await using var stream = new MemoryStream(pdfBytes);

        await Assert.ThrowsAsync<DataStoreException>(() => sut.SendMessageAsync(1, new SendConversationMessageRequest(
            "Will fail on DB save",
            stream,
            "evidence.pdf",
            "application/pdf",
            pdfBytes.Length)));

        Assert.Empty(storage.Files);
        Assert.Single(storage.DeletedKeys);
        Assert.Empty(emails.Enqueued);
    }

    [Fact]
    public async Task SendMessage_EmptyContentWithoutFile_ThrowsValidationException()
    {
        var (sut, handovers, _, assignments, verifications, _, _, _, _, _, _, _, _) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);

        SeedCaseWithExecutorAndVerifier(handovers, assignments, verifications);

        await Assert.ThrowsAsync<ValidationException>(() =>
            sut.SendMessageAsync(1, new SendConversationMessageRequest("   ")));
    }

    [Fact]
    public async Task SendMessage_OversizedOrInvalidMagicBytes_Throws413Or415()
    {
        var (sut, handovers, _, assignments, verifications, _, _, _, _, _, _, storage, _) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);

        SeedCaseWithExecutorAndVerifier(handovers, assignments, verifications);

        var oversized = new byte[10 * 1024 * 1024 + 1];
        await using (var s1 = new MemoryStream(oversized))
        {
            var ex413 = await Assert.ThrowsAsync<PayloadTooLargeException>(() =>
                sut.SendMessageAsync(1, new SendConversationMessageRequest(
                    null, s1, "big.pdf", "application/pdf", oversized.Length)));
            Assert.Equal(FileValidationRules.FileTooLargeCode, ex413.Code);
        }

        var fakePdf = Encoding.ASCII.GetBytes("NOT_A_PDF");
        await using (var s2 = new MemoryStream(fakePdf))
        {
            var ex415 = await Assert.ThrowsAsync<UnsupportedMediaTypeException>(() =>
                sut.SendMessageAsync(1, new SendConversationMessageRequest(
                    null, s2, "bad.pdf", "application/pdf", fakePdf.Length)));
            Assert.Equal(FileValidationRules.UnsupportedMediaTypeCode, ex415.Code);
        }

        Assert.Empty(storage.Files);
    }

    [Fact]
    public async Task GetMessages_ReturnsNewestFirstPaged_WithAttachmentMetadata()
    {
        var (sut, handovers, conversations, assignments, verifications, _, _, _, _, _, clock, _, _) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);

        SeedCaseWithExecutorAndVerifier(handovers, assignments, verifications);

        var doc = new HandoverDocument
        {
            HandoverDocumentId = 99,
            RequestId = 1,
            DocumentType = HandoverDocumentType.SupportingEvidence,
            Status = HandoverDocumentStatus.Active,
            FileName = "doc.pdf",
            FileType = "application/pdf",
            StoragePath = "secret/path/never-exposed.bin",
            Sha256 = new string('a', 64),
            SizeBytes = 123,
            ReviewRound = 1,
            UploadedBy = 30,
            CreatedAt = clock.UtcNow,
        };
        handovers.Documents.Add(doc);

        conversations.Conversations.Add(new Conversation
        {
            ConversationId = 5,
            RequestId = 1,
            Title = "Case HC-2026-ABCDEF",
            Type = ConversationType.HandoverReview,
        });

        var t0 = clock.UtcNow;
        conversations.Messages.AddRange(
        [
            new Message { MessageId = 1, ConversationId = 5, SenderId = 20, Content = "First", MessageType = MessageType.Text, SentAt = t0 },
            new Message { MessageId = 2, ConversationId = 5, SenderId = 30, Content = "Second", MessageType = MessageType.TextWithAttachment, HandoverDocumentId = 99, SentAt = t0.AddMinutes(1) },
            new Message { MessageId = 3, ConversationId = 5, SenderId = 20, Content = "Third", MessageType = MessageType.Text, SentAt = t0.AddMinutes(2) },
        ]);

        var page1 = await sut.GetMessagesAsync(1, page: 1, pageSize: 2);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(3, page1.Items[0].MessageId);
        Assert.Equal(RoleNames.Executor, page1.Items[0].SenderRole);
        Assert.Equal(2, page1.Items[1].MessageId);
        Assert.Equal(RoleNames.LegalVerifier, page1.Items[1].SenderRole);
        Assert.NotNull(page1.Items[1].Attachment);
        Assert.Equal(99, page1.Items[1].Attachment!.DocumentId);
        Assert.Equal("doc.pdf", page1.Items[1].Attachment!.FileName);

        var page2 = await sut.GetMessagesAsync(1, page: 2, pageSize: 2);
        var single = Assert.Single(page2.Items);
        Assert.Equal(1, single.MessageId);
    }

    [Fact]
    public async Task GetMessages_WhenNoConversationExists_ReturnsEmptyPage()
    {
        var (sut, handovers, _, assignments, verifications, _, _, _, _, _, _, _, _) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);

        SeedCaseWithExecutorAndVerifier(handovers, assignments, verifications);

        var page = await sut.GetMessagesAsync(1, page: 1, pageSize: 20);
        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [Fact]
    public async Task MarkRead_OnlyMarksUnreadMessagesFromOtherSender()
    {
        var (sut, handovers, conversations, assignments, verifications, _, _, tx, _, _, clock, _, _) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);

        SeedCaseWithExecutorAndVerifier(handovers, assignments, verifications);
        conversations.Conversations.Add(new Conversation
        {
            ConversationId = 5,
            RequestId = 1,
            Title = "Case HC-2026-ABCDEF",
            Type = ConversationType.HandoverReview,
        });

        var earlier = clock.UtcNow.AddHours(-1);
        conversations.Messages.AddRange(
        [
            new Message { MessageId = 1, ConversationId = 5, SenderId = 20, Content = "My own unread", MessageType = MessageType.Text, SentAt = earlier, IsRead = false },
            new Message { MessageId = 2, ConversationId = 5, SenderId = 30, Content = "Verifier already read", MessageType = MessageType.Text, SentAt = earlier.AddMinutes(1), IsRead = true, ReadAt = earlier.AddMinutes(2) },
            new Message { MessageId = 3, ConversationId = 5, SenderId = 30, Content = "Verifier unread 1", MessageType = MessageType.Text, SentAt = earlier.AddMinutes(3), IsRead = false },
            new Message { MessageId = 4, ConversationId = 5, SenderId = 30, Content = "Verifier unread 2", MessageType = MessageType.Text, SentAt = earlier.AddMinutes(4), IsRead = false },
        ]);

        var result = await sut.MarkReadAsync(1);

        Assert.Equal(2, result.MarkedCount);
        Assert.Equal(clock.UtcNow, result.ReadAt);
        Assert.Equal(1, tx.SaveChangesCallCount);

        Assert.False(conversations.Messages[0].IsRead);
        Assert.Null(conversations.Messages[0].ReadAt);
        Assert.Equal(earlier.AddMinutes(2), conversations.Messages[1].ReadAt);
        Assert.True(conversations.Messages[2].IsRead);
        Assert.Equal(clock.UtcNow, conversations.Messages[2].ReadAt);
        Assert.True(conversations.Messages[3].IsRead);
        Assert.Equal(clock.UtcNow, conversations.Messages[3].ReadAt);
    }

    [Theory]
    [InlineData(999, RoleNames.Executor, ExecutorAssignmentStatus.Active)]
    [InlineData(20, RoleNames.Executor, ExecutorAssignmentStatus.Pending)]
    [InlineData(888, RoleNames.LegalVerifier, ExecutorAssignmentStatus.Active)]
    [InlineData(10, RoleNames.Owner, ExecutorAssignmentStatus.Active)]
    public async Task UnauthorizedActor_ThrowsNotFoundAndRecordsDeniedAudit(
        int actorId, string role, ExecutorAssignmentStatus assignmentStatus)
    {
        var (sut, handovers, _, assignments, verifications, _, audit, _, _, _, _, _, _) =
            CreateSut(currentUserId: actorId, roles: [role]);

        SeedCaseWithExecutorAndVerifier(
            handovers,
            assignments,
            verifications,
            status: HandoverRequestStatus.Pending_Legal,
            assignmentStatus: assignmentStatus);

        await Assert.ThrowsAsync<NotFoundException>(() => sut.GetMessagesAsync(1, 1, 20));
        await Assert.ThrowsAsync<NotFoundException>(() => sut.SendMessageAsync(1, new SendConversationMessageRequest("hi")));
        await Assert.ThrowsAsync<NotFoundException>(() => sut.MarkReadAsync(1));

        Assert.Equal(3, audit.Entries.Count(e =>
            e.UserId == actorId
            && e.Result == AuditResults.Denied
            && e.EntityType == "HandoverRequest"
            && e.EntityId == 1));
    }

    [Theory]
    [InlineData(HandoverRequestStatus.Completed)]
    [InlineData(HandoverRequestStatus.Rejected)]
    [InlineData(HandoverRequestStatus.Declined)]
    [InlineData(HandoverRequestStatus.Cancelled)]
    public async Task TerminalCase_AllowsReadAndMarkRead_RejectsSendWithConversationReadOnly(HandoverRequestStatus terminalStatus)
    {
        var (sut, handovers, conversations, assignments, verifications, _, _, _, emails, _, clock, storage, _) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);

        SeedCaseWithExecutorAndVerifier(
            handovers,
            assignments,
            verifications,
            status: terminalStatus,
            assignmentStatus: ExecutorAssignmentStatus.Completed);

        conversations.Conversations.Add(new Conversation
        {
            ConversationId = 5,
            RequestId = 1,
            Title = "Case HC-2026-ABCDEF",
            Type = ConversationType.HandoverReview,
        });
        conversations.Messages.Add(new Message
        {
            MessageId = 1,
            ConversationId = 5,
            SenderId = 30,
            Content = "Final decision note",
            MessageType = MessageType.Text,
            SentAt = clock.UtcNow.AddMinutes(-10),
            IsRead = false,
        });

        var page = await sut.GetMessagesAsync(1, 1, 20);
        Assert.Single(page.Items);

        var readResult = await sut.MarkReadAsync(1);
        Assert.Equal(1, readResult.MarkedCount);

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            sut.SendMessageAsync(1, new SendConversationMessageRequest("Late reply")));
        Assert.Equal("CONVERSATION_READ_ONLY", ex.Code);
        Assert.Empty(storage.Files);
        Assert.Empty(emails.Enqueued);
    }
}
