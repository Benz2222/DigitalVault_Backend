using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Access;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Executor;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.BLL.Services.Legal;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class HandoverServiceTests
{

    private static (
        HandoverService Sut,
        FakeHandoverRequestRepository Handovers,
        FakeExecutorAssignmentRepository Assignments,
        FakeLegalVerificationRepository Verifications,
        FakeVaultRepository Vaults,
        FakeNotificationRepository NotifRepo,
        FakeAuditService Audit,
        FakeTransactionManager Tx,
        FakeEmailDispatcher Emails,
        FakeCurrentUser CurrentUser,
        FakeClock Clock,
        InMemoryFileStorage Storage,
        EncryptionService Encryption)
        CreateSut(int currentUserId = 20, IReadOnlyCollection<string>? roles = null, params int[] randomValues)
        => CreateSut(null, currentUserId, roles, randomValues);

    private static (
        HandoverService Sut,
        FakeHandoverRequestRepository Handovers,
        FakeExecutorAssignmentRepository Assignments,
        FakeLegalVerificationRepository Verifications,
        FakeVaultRepository Vaults,
        FakeNotificationRepository NotifRepo,
        FakeAuditService Audit,
        FakeTransactionManager Tx,
        FakeEmailDispatcher Emails,
        FakeCurrentUser CurrentUser,
        FakeClock Clock,
        InMemoryFileStorage Storage,
        EncryptionService Encryption)
        CreateSut(FakeProofOfLifeRepository? proofOfLife, int currentUserId, IReadOnlyCollection<string>? roles, int[] randomValues)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser
        {
            UserId = currentUserId,
            Roles = roles ?? [RoleNames.Executor],
        };
        var handovers = new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount);
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var verifications = new FakeLegalVerificationRepository();
        var vaults = new FakeVaultRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();
        var storage = new InMemoryFileStorage();
        var random = new FakeRandomProvider(randomValues);

        var kek = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        var encryption = new EncryptionService(Options.Create(new EncryptionOptions
        {
            CurrentKekVersion = 1,
            Keks = new Dictionary<string, string> { ["1"] = kek },
        }));
        var protector = new AssetSecretProtector(encryption);

        var handoverOptions = Options.Create(HandoverTestOptions.DefaultHandover);

        var selection = new ExecutorSelectionService(
            assignments, vaults, notifRepo, notifications, audit, random, tx, emails, clock, handoverOptions);

        var verifierAssignment = new LegalVerifierAssignmentService(
            verifications, notifRepo, notifications, audit, random, tx, clock, handoverOptions);

        var caseAccess = new CaseAccessService(handovers, assignments, audit, tx);

        var sut = new HandoverService(
            handovers,
            vaults,
            assignments,
            verifications,
            notifRepo,
            caseAccess,
            selection,
            verifierAssignment,
            encryption,
            protector,
            storage,
            notifications,
            audit,
            tx,
            emails,
            currentUser,
            random,
            clock,
            handoverOptions,
            proofOfLife: proofOfLife);

        return (sut, handovers, assignments, verifications, vaults, notifRepo, audit, tx, emails, currentUser, clock, storage, encryption);
    }

    private static (Vault Vault, ExecutorAssignment Assignment, User Owner, User Executor) SeedActiveVaultWithExecutor(
        FakeVaultRepository vaults,
        FakeExecutorAssignmentRepository assignments,
        EncryptionService encryption,
        DateTime now,
        int ownerId = 10,
        int executorId = 20)
    {
        var protector = new AssetSecretProtector(encryption);
        var owner = new User { UserId = ownerId, FullName = "Owner One", Email = "owner@test.dev", Status = UserStatus.Active };
        var executor = new User { UserId = executorId, FullName = "Exec One", Email = "exec@test.dev", Status = UserStatus.Active };
        var vault = new Vault
        {
            VaultId = 1,
            OwnerId = ownerId,
            Owner = owner,
            VaultName = "Primary Vault",
            Description = "Main vault",
            Status = VaultStatus.Active,
            HandoverInstructionsEncrypted = encryption.Encrypt(
                Encoding.UTF8.GetBytes("Deliver hardware key to beneficiary."),
                ownerId,
                "vault-instructions:1"),
        };

        var dek = Enumerable.Range(10, 32).Select(i => (byte)i).ToArray();
        var asset = new DigitalAsset
        {
            AssetId = 100,
            VaultId = 1,
            AssetName = "Bitcoin Cold Wallet",
            AssetType = "CryptoWallet",
            Description = "Hardware wallet",
            Status = AssetStatus.Active,
            EncryptedPayload = [1, 2, 3, 4],
            HandoverInstructionsEncrypted = protector.EncryptInstructions(
                dek,
                assetId: 100,
                keyVersion: 1,
                Encoding.UTF8.GetBytes("Verify physical envelope in safe.")),
            EncryptionKeys =
            [
                new EncryptionKey
                {
                    KeyId = 1,
                    AssetId = 100,
                    KeyVersion = 1,
                    Algorithm = AssetSecretProtector.Algorithm,
                    Status = "Active",
                    EncryptedKey = protector.WrapDataKey(dek, ownerId, 100),
                },
            ],
            BeneficiaryAssignments =
            [
                new BeneficiaryAssignment
                {
                    AssignmentId = 50,
                    AssetId = 100,
                    BeneficiaryId = 30,
                    Allocation = 100m,
                    Status = BeneficiaryAssignmentStatus.Active,
                    Beneficiary = new User { UserId = 30, FullName = "Beneficiary One", Email = "ben1@test.dev" },
                },
            ],
        };
        vault.DigitalAssets.Add(asset);
        vaults.Vaults.Add(vault);

        var assignment = new ExecutorAssignment
        {
            ExecutorAssignmentId = 7,
            VaultId = 1,
            ExecutorId = executorId,
            Executor = executor,
            Vault = vault,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedByUserId = ownerId,
            AssignedAt = now.AddDays(-5),
            RespondedAt = now.AddDays(-4),
        };
        assignments.Assignments.Add(assignment);
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            executorId, executor.FullName, executor.Email, UserStatus.Active, null, true, false, false, 1, false, true));

        return (vault, assignment, owner, executor);
    }

    private static HandoverRequest SeedOpenRequest(
        FakeHandoverRequestRepository handovers,
        Vault vault,
        User executor,
        HandoverRequestStatus status,
        DateTime now,
        DateTime? deadline = null)
    {
        var req = new HandoverRequest
        {
            RequestId = 1,
            VaultId = vault.VaultId,
            Vault = vault,
            ExecutorId = executor.UserId,
            Executor = executor,
            CaseNumber = "HC-2026-ABCDEF",
            RequestType = status == HandoverRequestStatus.Pending_Executor
                ? HandoverRequestType.DeadManSwitch
                : HandoverRequestType.ExecutorReport,
            Status = status,
            InitiatedAt = now.AddHours(-2),
            ExecutorAcceptDeadline = deadline,
        };
        vault.Status = VaultStatus.UnderHandover;
        handovers.Requests.Add(req);
        return req;
    }

    private static async Task<HandoverCaseDetailDto> DetailWithPolAsync(Func<DateTime, ProofOfLife?> pol)
    {
        var repo = new FakeProofOfLifeRepository();
        var (sut, _, assignments, verifications, vaults, _, _, _, _, _, clock, _, encryption) =
            CreateSut(repo, 20, [RoleNames.Executor], [0]);
        var (_, assignment, _, _) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        verifications.Candidates.Add(new VerifierCandidateSnapshot(
            101, "Verifier 1", "v1@test.dev", UserStatus.Active, null, true, false, 0, true));
        var row = pol(clock.UtcNow);
        if (row is not null)
        {
            repo.Items.Add(row);
        }

        var opened = await sut.OpenByExecutorAsync(assignment.ExecutorAssignmentId);
        return await sut.GetExecutorCaseDetailAsync(opened.CaseId);
    }

    [Fact]
    public async Task ExecutorCaseDetail_OwnerOverdue_ReturnsWholeOverdueDays()
    {
        var detail = await DetailWithPolAsync(now => new ProofOfLife
        {
            UserId = 10,
            LastPingAt = now.AddDays(-41),
            NextPingDue = now.AddDays(-11).AddHours(-5),
            Status = ProofOfLifeStatus.Warning,
        });

        Assert.Equal(11, detail.OwnerProofOfLifeOverdueDays);
        Assert.Equal("Warning", detail.OwnerProofOfLifeStatus);
        Assert.NotNull(detail.OwnerLastProofOfLifeAt);
        Assert.NotNull(detail.OwnerProofOfLifeDueAt);
    }

    [Fact]
    public async Task ExecutorCaseDetail_OwnerNotOverdue_ReturnsZeroDays()
    {
        var detail = await DetailWithPolAsync(now => new ProofOfLife
        {
            UserId = 10,
            LastPingAt = now.AddDays(-5),
            NextPingDue = now.AddDays(25),
            Status = ProofOfLifeStatus.Active,
        });

        Assert.Equal(0, detail.OwnerProofOfLifeOverdueDays);
        Assert.Equal("Active", detail.OwnerProofOfLifeStatus);
    }

    [Fact]
    public async Task ExecutorCaseDetail_NoProofOfLifeRow_ReturnsNullFields()
    {
        var detail = await DetailWithPolAsync(_ => null);

        Assert.Null(detail.OwnerLastProofOfLifeAt);
        Assert.Null(detail.OwnerProofOfLifeDueAt);
        Assert.Null(detail.OwnerProofOfLifeStatus);
        Assert.Null(detail.OwnerProofOfLifeOverdueDays);
    }

    [Fact]
    public async Task HappyPath_OpenUploadSubmitAndComplete_Succeeds()
    {
        var (sut, handovers, assignments, verifications, vaults, notifRepo, audit, _, emails, _, clock, storage, encryption) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor], randomValues: 0);

        var (vault, assignment, _, _) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        verifications.Candidates.Add(new VerifierCandidateSnapshot(
            101, "Verifier 1", "v1@test.dev", UserStatus.Active, null, true, false, 0, true));

        // 1. Open case
        var opened = await sut.OpenByExecutorAsync(assignment.ExecutorAssignmentId);
        Assert.Equal("Draft", opened.Status);
        Assert.Equal(VaultStatus.UnderHandover, vault.Status);
        Assert.DoesNotContain(notifRepo.Items, n => n.UserId == 30);
        Assert.Contains(notifRepo.Items, n => n.UserId == 10 && n.Type == "HandoverOpened");
        Assert.Single(emails.Enqueued);

        // 2. Detail returns decrypted instructions (vault + asset) and NO secret payload
        var detail = await sut.GetExecutorCaseDetailAsync(opened.CaseId);
        Assert.Equal("Deliver hardware key to beneficiary.", detail.VaultHandoverInstructions);
        var assetDto = Assert.Single(detail.Assets);
        Assert.Equal("Verify physical envelope in safe.", assetDto.HandoverInstructions);
        var benDto = Assert.Single(assetDto.Beneficiaries);
        Assert.Equal("Pending", benDto.Status);
        Assert.Equal(100m, benDto.Allocation);

        // 3. Upload first DeathCertificate, then supersede with second
        var pdf1 = "%PDF-1.7\nfirst"u8.ToArray();
        await using var s1 = new MemoryStream(pdf1);
        var doc1 = await sut.UploadDeathCertificateAsync(
            opened.CaseId, new UploadHandoverDocumentRequest(s1, "cert1.pdf", "application/pdf", pdf1.Length, null));
        Assert.Equal("DeathCertificate", doc1.DocumentType);
        Assert.Equal("Active", doc1.Status);

        var pdf2 = "%PDF-1.7\nsecond"u8.ToArray();
        await using var s2 = new MemoryStream(pdf2);
        var doc2 = await sut.UploadDeathCertificateAsync(
            opened.CaseId, new UploadHandoverDocumentRequest(s2, "../evil\"cert2.pdf", "application/pdf", pdf2.Length, null));
        Assert.Equal("Active", doc2.Status);
        Assert.Equal(HandoverDocumentStatus.Superseded, handovers.Documents.Single(d => d.HandoverDocumentId == doc1.DocumentId).Status);

        // 4. Upload SupportingEvidence & download + verify SHA256 + sanitized filename
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02 };
        await using var s3 = new MemoryStream(png);
        var doc3 = await sut.UploadDocumentAsync(
            opened.CaseId, new UploadHandoverDocumentRequest(s3, "evidence.png", "image/png", png.Length, "SupportingEvidence"));
        Assert.Equal("SupportingEvidence", doc3.DocumentType);

        var downloaded = await sut.DownloadExecutorDocumentAsync(opened.CaseId, doc2.DocumentId);
        Assert.Equal(pdf2, downloaded.Content);
        Assert.Equal("evil_cert2.pdf", downloaded.FileName);
        Assert.Equal(3, storage.Files.Count);

        // 5. Submit for legal review
        var submitted = await sut.SubmitForLegalReviewAsync(opened.CaseId, new SubmitHandoverRequest("All verified."));
        Assert.Equal("Pending_Legal", submitted.Status);
        Assert.NotNull(submitted.SubmittedAt);
        var lv = Assert.Single(verifications.Verifications);
        Assert.Equal(101, lv.VerifierId);
        Assert.Equal(1, lv.Round);

        // 6. Move to Approved (simulating legal approval) and Release grants to beneficiaries
        var req = handovers.Requests.Single(r => r.RequestId == opened.CaseId);
        req.Status = HandoverRequestStatus.Approved;
        var released = await sut.ReleaseCaseAsync(opened.CaseId, new ReleaseHandoverRequest("Releasing access grants."));
        Assert.Equal("In_Progress", released.Status);
        Assert.Equal(VaultStatus.Released, vault.Status);
        var grant = Assert.Single(handovers.Cases);
        Assert.Equal(HandoverCaseStatus.In_Progress, grant.Status);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverReleased && e.UserId == 20);
    }

    [Fact]
    public async Task SubmitForLegalReviewAsync_WithoutAnyEvidence_Throws422EvidenceRequired_AndKeepsDraft()
    {
        var (sut, handovers, assignments, verifications, vaults, _, audit, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Draft, clock.UtcNow);
        verifications.Candidates.Add(new VerifierCandidateSnapshot(
            101, "Verifier 1", "v1@test.dev", UserStatus.Active, null, true, false, 0, true));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            sut.SubmitForLegalReviewAsync(req.RequestId, new SubmitHandoverRequest("Nothing uploaded")));

        Assert.Equal("EVIDENCE_REQUIRED", ex.Code);
        Assert.Equal(HandoverRequestStatus.Draft, req.Status);
        Assert.Empty(verifications.Verifications);
        Assert.DoesNotContain(audit.Entries, e => e.Action == AuditActions.HandoverSubmitted);
    }

    [Theory]
    [InlineData(HandoverDocumentType.SupportingEvidence)]
    [InlineData(HandoverDocumentType.AdditionalInformation)]
    [InlineData(HandoverDocumentType.DeathCertificate)]
    public async Task SubmitForLegalReviewAsync_WithAnyEvidenceDocumentWithoutDeathCertificate_TransitionsToPendingLegal(
        HandoverDocumentType type)
    {
        var (sut, handovers, assignments, verifications, vaults, _, audit, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Draft, clock.UtcNow);
        verifications.Candidates.Add(new VerifierCandidateSnapshot(
            101, "Verifier 1", "v1@test.dev", UserStatus.Active, null, true, false, 0, true));
        handovers.Documents.Add(new HandoverDocument
        {
            HandoverDocumentId = 1,
            RequestId = req.RequestId,
            DocumentType = type,
            Status = HandoverDocumentStatus.Active,
            FileName = "evidence.pdf",
            FileType = "application/pdf",
            StoragePath = "handover/1/evidence.bin",
            Sha256 = new string('b', 64),
            SizeBytes = 100,
            ReviewRound = 1,
            UploadedBy = executor.UserId,
            CreatedAt = clock.UtcNow,
        });

        var submitted = await sut.SubmitForLegalReviewAsync(req.RequestId, new SubmitHandoverRequest("Submitting with evidence"));

        Assert.Equal("Pending_Legal", submitted.Status);
        Assert.NotNull(submitted.SubmittedAt);
        Assert.Single(verifications.Verifications, v => v.RequestId == req.RequestId);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverSubmitted && e.Result == AuditResults.Success);
    }

    [Theory]
    [InlineData(HandoverRequestStatus.Pending_Legal)]
    [InlineData(HandoverRequestStatus.Completed)]
    [InlineData(HandoverRequestStatus.Cancelled)]
    public async Task UploadDeathCertificateAsync_InWrongState_Throws409(HandoverRequestStatus status)
    {
        var (sut, handovers, assignments, _, vaults, _, _, _, _, _, clock, storage, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, status, clock.UtcNow);

        var pdf = "%PDF-1.7\ntest"u8.ToArray();
        await using var stream = new MemoryStream(pdf);

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            sut.UploadDeathCertificateAsync(req.RequestId, new UploadHandoverDocumentRequest(stream, "cert.pdf", "application/pdf", pdf.Length, null)));

        Assert.Equal("HANDOVER_INVALID_STATE", ex.Code);
        Assert.Empty(storage.Files);
    }

    [Fact]
    public async Task UploadDeathCertificateAsync_WrongMagicBytes_Throws415AndWritesNoBlob()
    {
        var (sut, handovers, assignments, _, vaults, _, _, _, _, _, clock, storage, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Draft, clock.UtcNow);

        var fakePdf = Encoding.UTF8.GetBytes("MZ-not-a-pdf");
        await using var stream = new MemoryStream(fakePdf);

        var ex = await Assert.ThrowsAsync<UnsupportedMediaTypeException>(() =>
            sut.UploadDeathCertificateAsync(req.RequestId, new UploadHandoverDocumentRequest(stream, "cert.pdf", "application/pdf", fakePdf.Length, null)));

        Assert.Equal(FileValidationRules.UnsupportedMediaTypeCode, ex.Code);
        Assert.Empty(storage.Files);
    }

    [Fact]
    public async Task UploadDeathCertificateAsync_Oversize_Throws413AndWritesNoBlob()
    {
        var (sut, handovers, assignments, _, vaults, _, _, _, _, _, clock, storage, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Draft, clock.UtcNow);

        var bigBytes = new byte[10 * 1024 * 1024 + 1];
        await using var stream = new MemoryStream(bigBytes);

        var ex = await Assert.ThrowsAsync<PayloadTooLargeException>(() =>
            sut.UploadDeathCertificateAsync(req.RequestId, new UploadHandoverDocumentRequest(stream, "big.pdf", "application/pdf", bigBytes.Length, null)));

        Assert.Equal(FileValidationRules.FileTooLargeCode, ex.Code);
        Assert.Empty(storage.Files);
    }

    [Fact]
    public async Task UploadDeathCertificateAsync_WhenTransactionFails_DoesNotSaveDocumentOrAudit()
    {
        var (sut, handovers, assignments, _, vaults, _, audit, tx, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Draft, clock.UtcNow);

        tx.OnSaveChanges = () => throw new InvalidOperationException("Simulated DB error.");

        var pdf = "%PDF-1.7\ntest"u8.ToArray();
        await using var stream = new MemoryStream(pdf);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.UploadDeathCertificateAsync(req.RequestId, new UploadHandoverDocumentRequest(stream, "cert.pdf", "application/pdf", pdf.Length, null)));

        Assert.Empty(audit.Entries);
    }

    [Theory]
    [InlineData("death-certificate", AuditActions.HandoverDeathCertificateUploaded)]
    [InlineData("documents", AuditActions.HandoverDocumentUploaded)]
    [InlineData("submit", AuditActions.HandoverSubmitted)]
    [InlineData("release", AuditActions.HandoverReleased)]
    [InlineData("accept", AuditActions.HandoverAccepted)]
    [InlineData("decline", AuditActions.HandoverDeclined)]
    public async Task SensitiveExecutorActions_ByUnassignedExecutor_Throw404AndRecordDeniedAudit(
        string actionName, string expectedAuditAction)
    {
        var (sut, handovers, assignments, _, vaults, _, audit, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 99, roles: [RoleNames.Executor]);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Draft, clock.UtcNow);

        var pdf = "%PDF-1.7\ntest"u8.ToArray();
        await using var stream = new MemoryStream(pdf);

        await Assert.ThrowsAsync<NotFoundException>(() => actionName switch
        {
            "death-certificate" => sut.UploadDeathCertificateAsync(
                req.RequestId, new UploadHandoverDocumentRequest(stream, "cert.pdf", "application/pdf", pdf.Length, null)),
            "documents" => sut.UploadDocumentAsync(
                req.RequestId, new UploadHandoverDocumentRequest(stream, "doc.pdf", "application/pdf", pdf.Length, "SupportingEvidence")),
            "submit" => sut.SubmitForLegalReviewAsync(req.RequestId, new SubmitHandoverRequest(null)),
            "release" => sut.ReleaseCaseAsync(req.RequestId, new ReleaseHandoverRequest(null)),
            "accept" => sut.AcceptCaseAsync(req.RequestId),
            "decline" => sut.DeclineCaseAsync(req.RequestId, new DeclineCaseRequest("Cannot serve")),
            _ => throw new ArgumentOutOfRangeException(nameof(actionName)),
        });

        Assert.Contains(audit.Entries, e =>
            e.UserId == 99
            && e.Action == expectedAuditAction
            && e.Result == AuditResults.Denied
            && e.EntityType == "HandoverRequest"
            && e.EntityId == req.RequestId);
    }

    [Fact]
    public async Task DeclineCaseAsync_ReplacesAssignmentAndAssignsNewRandomExecutor()
    {
        var (sut, handovers, assignments, _, vaults, _, audit, tx, emails, _, clock, _, encryption) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor], randomValues: 0);
        var (vault, oldAssignment, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(
            handovers, vault, executor, HandoverRequestStatus.Pending_Executor, clock.UtcNow, clock.UtcNow.AddDays(5));

        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            21, "Exec Two", "exec2@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        var saveBefore = tx.SaveChangesCallCount;
        var dto = await sut.DeclineCaseAsync(req.RequestId, new DeclineCaseRequest("Conflict of interest"));

        Assert.Equal(ExecutorAssignmentStatus.Declined, oldAssignment.Status);
        Assert.True(assignments.SaveChangesAtLastAdd > saveBefore);
        Assert.Equal("Pending_Executor", dto.Status);
        Assert.Equal(21, dto.ExecutorId);
        Assert.Equal("Exec Two", dto.ExecutorName);
        Assert.NotNull(dto.ExecutorAcceptDeadline);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverDeclined && e.Result == AuditResults.Success);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorRandomAssigned);
        Assert.True(emails.Enqueued.Count >= 2);
    }

    [Fact]
    public async Task DeclineCaseAsync_NoReplacementAvailable_ClearsExecutorIdAndNotifiesOwnerAndAdmin()
    {
        var (sut, handovers, assignments, _, vaults, notifRepo, _, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);
        var (vault, oldAssignment, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(
            handovers, vault, executor, HandoverRequestStatus.Pending_Executor, clock.UtcNow, clock.UtcNow.AddDays(5));

        var dto = await sut.DeclineCaseAsync(req.RequestId, new DeclineCaseRequest("Unavailable"));

        Assert.Equal(ExecutorAssignmentStatus.Declined, oldAssignment.Status);
        Assert.Null(dto.ExecutorId);
        Assert.Equal("Pending_Executor", dto.Status);
        Assert.Contains(notifRepo.Items, n => n.UserId == 10 && n.Type == "HandoverDeclined");
        Assert.Contains(notifRepo.Items, n => n.UserId == 900 && n.Type == "HandoverReassignmentRequired");
    }

    [Fact]
    public async Task AcceptCaseAsync_PromotesPendingAssignmentAndMovesCaseToDraft()
    {
        var (sut, handovers, assignments, _, vaults, _, audit, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);
        var (vault, assignment, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        assignment.Status = ExecutorAssignmentStatus.Pending;
        var req = SeedOpenRequest(
            handovers, vault, executor, HandoverRequestStatus.Pending_Executor, clock.UtcNow, clock.UtcNow.AddDays(3));

        var dto = await sut.AcceptCaseAsync(req.RequestId);

        Assert.Equal("Draft", dto.Status);
        Assert.Null(dto.ExecutorAcceptDeadline);
        Assert.Equal(ExecutorAssignmentStatus.Active, assignment.Status);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverAccepted && e.Result == AuditResults.Success);
    }

    [Fact]
    public async Task GetTimelineAsync_MasksLegalVerifierNameForOwner_AndShowsForAdmin()
    {
        var (sut, handovers, assignments, _, vaults, _, _, _, _, currentUser, clock, _, encryption) =
            CreateSut(currentUserId: 10, roles: [RoleNames.Owner]);
        var (vault, _, owner, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Pending_Legal, clock.UtcNow);

        var verifier = new User { UserId = 101, FullName = "Vo Thi Lan", Email = "v@test.dev" };
        handovers.Histories.AddRange(
        [
            new HandoverStatusHistory
            {
                HistoryId = 1,
                RequestId = req.RequestId,
                FromStatus = null,
                ToStatus = HandoverRequestStatus.Draft,
                Action = "OpenCollectingEvidence",
                ActorUserId = executor.UserId,
                ActorRole = RoleNames.Executor,
                ActorUser = executor,
                OccurredAt = clock.UtcNow.AddHours(-2),
            },
            new HandoverStatusHistory
            {
                HistoryId = 2,
                RequestId = req.RequestId,
                FromStatus = HandoverRequestStatus.Pending_Legal,
                ToStatus = HandoverRequestStatus.Additional_Info,
                Action = "VerifierRequestInfo",
                ActorUserId = verifier.UserId,
                ActorRole = RoleNames.LegalVerifier,
                ActorUser = verifier,
                Reason = "Need clearer scan",
                OccurredAt = clock.UtcNow.AddHours(-1),
            },
        ]);

        // Owner sees masked verifier name
        var ownerTimeline = await sut.GetTimelineAsync(req.RequestId);
        Assert.Equal(2, ownerTimeline.Count);
        Assert.Equal(executor.FullName, ownerTimeline[0].ActorName);
        Assert.Equal(RoleNames.LegalVerifier, ownerTimeline[1].ActorRole);
        Assert.Null(ownerTimeline[1].ActorName);

        // Admin sees full verifier name
        currentUser.UserId = 900;
        currentUser.Roles = [RoleNames.Admin];
        var adminTimeline = await sut.GetTimelineAsync(req.RequestId);
        Assert.Equal("Vo Thi Lan", adminTimeline[1].ActorName);

        // Unrelated user gets 404
        currentUser.UserId = owner.UserId + 500;
        currentUser.Roles = [RoleNames.Owner];
        await Assert.ThrowsAsync<NotFoundException>(() => sut.GetTimelineAsync(req.RequestId));
    }

    [Fact]
    public async Task ProcessExpiredCaseAcceptancesAsync_ReassignsExpiredCases()
    {
        var (sut, handovers, assignments, _, vaults, _, audit, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor], randomValues: 0);
        var (vault, oldAssignment, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(
            handovers, vault, executor, HandoverRequestStatus.Pending_Executor, clock.UtcNow.AddDays(-8), clock.UtcNow.AddDays(-1));

        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            21, "Exec Two", "exec2@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        var count = await sut.ProcessExpiredCaseAcceptancesAsync();

        Assert.Equal(1, count);
        Assert.Equal(ExecutorAssignmentStatus.Declined, oldAssignment.Status);
        Assert.Equal(21, req.ExecutorId);
        Assert.Equal(HandoverRequestStatus.Pending_Executor, req.Status);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorTimedOut);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorRandomAssigned);
    }

    [Fact]
    public async Task OpenByExecutorAsync_WhenAlreadyOpenOrAssignmentPending_Throws409()
    {
        var (sut, handovers, assignments, _, vaults, _, _, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, assignment, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);

        // Assignment still Pending -> 409 EXECUTOR_INVALID_STATE
        assignment.Status = ExecutorAssignmentStatus.Pending;
        var pendingEx = await Assert.ThrowsAsync<ConflictException>(() => sut.OpenByExecutorAsync(assignment.ExecutorAssignmentId));
        Assert.Equal("EXECUTOR_INVALID_STATE", pendingEx.Code);

        // Active assignment, but open handover case already exists -> 409 HANDOVER_ALREADY_OPEN
        assignment.Status = ExecutorAssignmentStatus.Active;
        SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Draft, clock.UtcNow);
        vault.Status = VaultStatus.Active; // isolate HasOpenForVaultAsync check
        var openEx = await Assert.ThrowsAsync<ConflictException>(() => sut.OpenByExecutorAsync(assignment.ExecutorAssignmentId));
        Assert.Equal("HANDOVER_ALREADY_OPEN", openEx.Code);
    }

    [Fact]
    public async Task AcceptCaseAsync_WhenDeadlineExpired_Throws409HandoverAcceptExpired()
    {
        var (sut, handovers, assignments, _, vaults, _, _, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(
            handovers, vault, executor, HandoverRequestStatus.Pending_Executor, clock.UtcNow.AddDays(-8), clock.UtcNow.AddMinutes(-1));

        var ex = await Assert.ThrowsAsync<ConflictException>(() => sut.AcceptCaseAsync(req.RequestId));
        Assert.Equal("HANDOVER_ACCEPT_EXPIRED", ex.Code);
    }

    [Fact]
    public async Task SubmitForLegalReviewAsync_NoEligibleVerifier_Throws422AndRecordsFailureAuditAndAdminNotif()
    {
        var (sut, handovers, assignments, _, vaults, notifRepo, audit, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Draft, clock.UtcNow);

        handovers.Documents.Add(new HandoverDocument
        {
            HandoverDocumentId = 1,
            RequestId = req.RequestId,
            DocumentType = HandoverDocumentType.DeathCertificate,
            Status = HandoverDocumentStatus.Active,
            FileName = "cert.pdf",
            FileType = "application/pdf",
            StoragePath = "handover/1/cert.bin",
            Sha256 = new string('a', 64),
            SizeBytes = 100,
            ReviewRound = 1,
            UploadedBy = executor.UserId,
            CreatedAt = clock.UtcNow,
        });

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            sut.SubmitForLegalReviewAsync(req.RequestId, new SubmitHandoverRequest("Ready")));

        Assert.Equal(LegalVerifierAssignmentService.NoEligibleLegalVerifierCode, ex.Code);
        Assert.Equal(HandoverRequestStatus.Draft, req.Status);
        Assert.Contains(audit.Entries, e =>
            e.Action == AuditActions.LegalVerifierAssignmentFailed && e.Result == AuditResults.Failure);
        Assert.Contains(notifRepo.Items, n => n.UserId == 900 && n.Type == "LegalVerifierAssignmentFailed");
    }

    [Fact]
    public async Task DownloadExecutorDocumentAsync_TamperedSha256_ThrowsDataStoreException()
    {
        var (sut, handovers, assignments, _, vaults, _, _, _, _, _, clock, storage, encryption) =
            CreateSut(currentUserId: 20);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Draft, clock.UtcNow);

        var pdf = "%PDF-1.7\nreal"u8.ToArray();
        storage.Files["handover/1/tampered.bin"] = encryption.Encrypt(pdf, executor.UserId, "handover-document");
        handovers.Documents.Add(new HandoverDocument
        {
            HandoverDocumentId = 77,
            RequestId = req.RequestId,
            DocumentType = HandoverDocumentType.DeathCertificate,
            Status = HandoverDocumentStatus.Active,
            FileName = "cert.pdf",
            FileType = "application/pdf",
            StoragePath = "handover/1/tampered.bin",
            Sha256 = new string('0', 64), // mismatch
            SizeBytes = pdf.Length,
            ReviewRound = 1,
            UploadedBy = executor.UserId,
            CreatedAt = clock.UtcNow,
        });

        await Assert.ThrowsAsync<DataStoreException>(() => sut.DownloadExecutorDocumentAsync(req.RequestId, 77));
    }

    [Fact]
    public async Task ReleaseCaseAsync_WhenApproved_CreatesGrantsAndRecordsExecutorActor()
    {
        var (sut, handovers, assignments, verifications, vaults, notifRepo, audit, _, emails, _, clock, _, encryption) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Approved, clock.UtcNow);

        verifications.Verifications.Add(new LegalVerification
        {
            VerificationId = 1,
            RequestId = req.RequestId,
            VerifierId = 101,
            Round = 1,
            Status = LegalVerificationStatus.Approved,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            SubmittedAt = clock.UtcNow.AddHours(-2),
            ReviewedAt = clock.UtcNow.AddHours(-1),
        });

        var released = await sut.ReleaseCaseAsync(req.RequestId, new ReleaseHandoverRequest("Verified and releasing."));

        Assert.Equal("In_Progress", released.Status);
        Assert.Equal(HandoverRequestStatus.In_Progress, req.Status);
        Assert.Equal(VaultStatus.Released, vault.Status);
        Assert.Equal(clock.UtcNow, req.ReleasedAt);

        var grant = Assert.Single(handovers.Cases);
        Assert.Equal(HandoverCaseStatus.In_Progress, grant.Status);
        Assert.Equal(clock.UtcNow, grant.GrantedAt);

        var history = Assert.Single(handovers.Histories);
        Assert.Equal(HandoverRequestStatus.Approved, history.FromStatus);
        Assert.Equal(HandoverRequestStatus.In_Progress, history.ToStatus);
        Assert.Equal(20, history.ActorUserId);
        Assert.Equal(RoleNames.Executor, history.ActorRole);
        Assert.Equal("Verified and releasing.", history.Reason);

        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverReleased && e.UserId == 20 && e.EntityId == req.RequestId);
        Assert.Contains(notifRepo.Items, n => n.UserId == 30 && n.Type == "InheritanceGranted");
        Assert.Equal(3, emails.Enqueued.Count); // executor + owner + beneficiary
    }

    [Fact]
    public async Task ReleaseCaseAsync_WhenDbFails_DoesNotEnqueueEmailOrChangeStatus()
    {
        var (sut, handovers, assignments, _, vaults, _, _, tx, emails, _, clock, _, encryption) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);
        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Approved, clock.UtcNow);

        tx.OnSaveChanges = () => throw new InvalidOperationException("Simulated DB failure.");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.ReleaseCaseAsync(req.RequestId, new ReleaseHandoverRequest("Fail")));

        Assert.Empty(emails.Enqueued);
    }

    [Fact]
    public async Task ReleaseCaseAsync_EnforcesCoolingOffPeriodWhenConfigured()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 20, Roles = [RoleNames.Executor] };
        var handovers = new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount);
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var verifications = new FakeLegalVerificationRepository();
        var vaults = new FakeVaultRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();
        var storage = new InMemoryFileStorage();
        var random = new FakeRandomProvider(0);
        var kek = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        var encryption = new EncryptionService(Options.Create(new EncryptionOptions
        {
            CurrentKekVersion = 1,
            Keks = new Dictionary<string, string> { ["1"] = kek },
        }));
        var protector = new AssetSecretProtector(encryption);
        var handoverOptions = Options.Create(new HandoverOptions
        {
            ExecutorAcceptSlaDays = 7,
            ExecutorMaxActiveCases = 10,
            LegalMaxActiveCases = 10,
            CoolingOffHours = 24,
            JobPollingIntervalMinutes = 60,
        });

        var sut = new HandoverService(
            handovers,
            vaults,
            assignments,
            verifications,
            notifRepo,
            new CaseAccessService(handovers, assignments, audit, tx),
            new ExecutorSelectionService(assignments, vaults, notifRepo, notifications, audit, random, tx, emails, clock, handoverOptions),
            new LegalVerifierAssignmentService(verifications, notifRepo, notifications, audit, random, tx, clock, handoverOptions),
            encryption,
            protector,
            storage,
            notifications,
            audit,
            tx,
            emails,
            currentUser,
            random,
            clock,
            handoverOptions);

        var (vault, _, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Approved, clock.UtcNow.AddHours(-30));
        req.LegalVerifications.Add(new LegalVerification
        {
            VerificationId = 1,
            RequestId = req.RequestId,
            VerifierId = 101,
            Round = 1,
            Status = LegalVerificationStatus.Approved,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            SubmittedAt = clock.UtcNow.AddHours(-30),
            ReviewedAt = clock.UtcNow.AddHours(-12), // still within 24h cooling-off
        });

        // Within cooling-off window -> 409 COOLING_OFF_ACTIVE
        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            sut.ReleaseCaseAsync(req.RequestId, new ReleaseHandoverRequest("Too early")));
        Assert.Equal("COOLING_OFF_ACTIVE", ex.Code);
        Assert.Equal(HandoverRequestStatus.Approved, req.Status);
        Assert.Empty(handovers.Cases);

        // Advance past 24h -> Executor can release
        clock.UtcNow = clock.UtcNow.AddHours(13);
        var released = await sut.ReleaseCaseAsync(req.RequestId, new ReleaseHandoverRequest("Cooling-off elapsed"));
        Assert.Equal("In_Progress", released.Status);
        Assert.Equal(HandoverRequestStatus.In_Progress, req.Status);
        Assert.Equal(VaultStatus.Released, vault.Status);
        Assert.Equal(clock.UtcNow, req.ReleasedAt);
        var grant = Assert.Single(handovers.Cases);
        Assert.Equal(HandoverCaseStatus.In_Progress, grant.Status);
    }

    [Fact]
    public async Task OpenByExecutorAsync_And_AcceptCaseAsync_WhenVaultClosed_ThrowVaultClosed()
    {
        var (sut, handovers, assignments, _, vaults, _, _, _, _, _, clock, _, encryption) =
            CreateSut(currentUserId: 20, roles: [RoleNames.Executor]);
        var (vault, assignment, _, executor) = SeedActiveVaultWithExecutor(vaults, assignments, encryption, clock.UtcNow);
        vault.Status = VaultStatus.Closed;

        var openEx = await Assert.ThrowsAsync<ConflictException>(() => sut.OpenByExecutorAsync(assignment.ExecutorAssignmentId));
        Assert.Equal("VAULT_CLOSED", openEx.Code);

        var req = SeedOpenRequest(handovers, vault, executor, HandoverRequestStatus.Pending_Executor, clock.UtcNow, clock.UtcNow.AddDays(7));
        vault.Status = VaultStatus.Closed;

        var acceptEx = await Assert.ThrowsAsync<ConflictException>(() => sut.AcceptCaseAsync(req.RequestId));
        Assert.Equal("VAULT_CLOSED", acceptEx.Code);
    }
}
