using System.Security.Cryptography;
using DigitalVault.BLL.Access;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Legal;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Legal;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class LegalReviewServiceTests
{

    private static (
        LegalReviewService Sut,
        FakeHandoverRequestRepository Handovers,
        FakeLegalVerificationRepository Verifications,
        FakeVaultRepository Vaults,
        FakeExecutorAssignmentRepository Assignments,
        FakeNotificationRepository NotifRepo,
        FakeAuditService Audit,
        FakeTransactionManager Tx,
        FakeEmailDispatcher Emails,
        FakeCurrentUser CurrentUser,
        FakeClock Clock,
        InMemoryFileStorage Storage,
        EncryptionService Encryption,
        SigningKeyService SigningKeys)
        CreateSut(int verifierUserId = 101, int coolingOffHours = 0)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser
        {
            UserId = verifierUserId,
            Roles = [RoleNames.LegalVerifier],
        };
        var handovers = new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount);
        var verifications = new FakeLegalVerificationRepository();
        var vaults = new FakeVaultRepository();
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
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

        var signingKeyService = new SigningKeyService(verifications, encryption, tx);
        var signatureService = new MockSignatureService(clock);
        var caseAccess = new CaseAccessService(handovers, assignments, audit, tx);
        var options = Options.Create(new HandoverOptions
        {
            ExecutorAcceptSlaDays = 7,
            ExecutorMaxActiveCases = 10,
            LegalMaxActiveCases = 10,
            CoolingOffHours = coolingOffHours,
            JobPollingIntervalMinutes = 60,
        });

        var sut = new LegalReviewService(
            handovers,
            verifications,
            vaults,
            signingKeyService,
            signatureService,
            caseAccess,
            encryption,
            storage,
            notifications,
            audit,
            tx,
            emails,
            currentUser,
            clock,
            options);

        return (sut, handovers, verifications, vaults, assignments, notifRepo, audit, tx, emails, currentUser, clock, storage, encryption, signingKeyService);
    }

    private static (
        Vault Vault,
        HandoverRequest Request,
        LegalVerification Verification,
        ExecutorAssignment ExecutorAssignment,
        HandoverDocument DeathCert)
        SeedPendingLegalCase(
            FakeVaultRepository vaults,
            FakeHandoverRequestRepository handovers,
            FakeLegalVerificationRepository verifications,
            FakeExecutorAssignmentRepository assignments,
            InMemoryFileStorage storage,
            EncryptionService encryption,
            DateTime now,
            int verifierId = 101,
            bool withDeathCert = true,
            bool withAllocations = true,
            bool withSupportingEvidence = false)
    {
        var owner = new User { UserId = 10, FullName = "Owner One", Email = "owner@test.dev", Status = UserStatus.Active };
        var executor = new User { UserId = 20, FullName = "Exec One", Email = "exec@test.dev", Status = UserStatus.Active };
        var verifier = new User { UserId = verifierId, FullName = "Verifier One", Email = $"verifier{verifierId}@test.dev", Status = UserStatus.Active };
        var ben1 = new User { UserId = 31, FullName = "Ben One", Email = "ben1@test.dev", Status = UserStatus.Active };
        var ben2 = new User { UserId = 32, FullName = "Ben Two", Email = "ben2@test.dev", Status = UserStatus.Active };

        var asset1 = new DigitalAsset
        {
            AssetId = 100,
            VaultId = 1,
            AssetName = "Hardware Wallet",
            AssetType = "CryptoWallet",
            Status = AssetStatus.Active,
            EncryptedPayload = [1, 2, 3, 4],
        };
        var asset2 = new DigitalAsset
        {
            AssetId = 101,
            VaultId = 1,
            AssetName = "Cloud Vault",
            AssetType = "Account",
            Status = AssetStatus.Active,
            EncryptedPayload = [5, 6, 7, 8],
        };

        if (withAllocations)
        {
            // Ben1 appears on 2 assets to test distinct beneficiary notifications + 3 total grants.
            asset1.BeneficiaryAssignments.Add(new BeneficiaryAssignment
            {
                AssignmentId = 201,
                AssetId = asset1.AssetId,
                BeneficiaryId = ben1.UserId,
                Allocation = 60.00m,
                Status = BeneficiaryAssignmentStatus.Active,
                Asset = asset1,
                Beneficiary = ben1,
            });
            asset1.BeneficiaryAssignments.Add(new BeneficiaryAssignment
            {
                AssignmentId = 202,
                AssetId = asset1.AssetId,
                BeneficiaryId = ben2.UserId,
                Allocation = 40.00m,
                Status = BeneficiaryAssignmentStatus.Active,
                Asset = asset1,
                Beneficiary = ben2,
            });
            asset2.BeneficiaryAssignments.Add(new BeneficiaryAssignment
            {
                AssignmentId = 203,
                AssetId = asset2.AssetId,
                BeneficiaryId = ben1.UserId,
                Allocation = 100.00m,
                Status = BeneficiaryAssignmentStatus.Active,
                Asset = asset2,
                Beneficiary = ben1,
            });
        }

        var vault = new Vault
        {
            VaultId = 1,
            OwnerId = owner.UserId,
            VaultName = "Primary Vault",
            Status = VaultStatus.UnderHandover,
            Owner = owner,
            DigitalAssets = [asset1, asset2],
        };
        vaults.Add(vault);

        var execAssignment = new ExecutorAssignment
        {
            ExecutorAssignmentId = 1,
            VaultId = vault.VaultId,
            ExecutorId = executor.UserId,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedByUserId = owner.UserId,
            AssignedAt = now.AddDays(-10),
            Executor = executor,
            Vault = vault,
        };
        assignments.Add(execAssignment);

        var req = new HandoverRequest
        {
            VaultId = vault.VaultId,
            ExecutorId = executor.UserId,
            CaseNumber = "HC-2026-000101",
            OpenedByUserId = executor.UserId,
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Pending_Legal,
            InitiatedAt = now.AddDays(-2),
            SubmittedAt = now.AddHours(-3),
            ConcurrencyStamp = Guid.NewGuid(),
            Vault = vault,
            Executor = executor,
        };
        handovers.Add(req);

        var verification = new LegalVerification
        {
            RequestId = req.RequestId,
            VerifierId = verifierId,
            Round = 1,
            Status = LegalVerificationStatus.Pending,
            SubmissionNote = "Uploaded verified death certificate",
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            CandidatePoolSize = 2,
            SubmittedAt = now.AddHours(-3),
            Request = req,
            Verifier = verifier,
        };
        verifications.Add(verification);
        req.LegalVerifications.Add(verification);

        var docBytes = "%PDF-1.7\nOfficial Death Certificate Content"u8.ToArray();
        var sha = FileValidationRules.ComputeSha256Hex(docBytes);
        var storagePath = $"handover/{req.RequestId}/cert.bin";
        storage.Files[storagePath] = encryption.Encrypt(docBytes, executor.UserId, "handover-document");

        var cert = new HandoverDocument
        {
            RequestId = req.RequestId,
            DocumentType = HandoverDocumentType.DeathCertificate,
            Status = withDeathCert ? HandoverDocumentStatus.Active : HandoverDocumentStatus.Superseded,
            FileName = "death-cert.pdf",
            FileType = "application/pdf",
            StoragePath = storagePath,
            IsEncrypted = true,
            Sha256 = sha,
            SizeBytes = docBytes.LongLength,
            ReviewRound = 1,
            UploadedBy = executor.UserId,
            CreatedAt = now.AddHours(-4),
        };
        handovers.AddDocument(cert);
        req.HandoverDocuments.Add(cert);

        if (withSupportingEvidence)
        {
            var evidence = new HandoverDocument
            {
                RequestId = req.RequestId,
                DocumentType = HandoverDocumentType.SupportingEvidence,
                Status = HandoverDocumentStatus.Active,
                FileName = "hospital-note.pdf",
                FileType = "application/pdf",
                StoragePath = $"handover/{req.RequestId}/evidence.bin",
                IsEncrypted = true,
                Sha256 = sha,
                SizeBytes = docBytes.LongLength,
                ReviewRound = 1,
                UploadedBy = executor.UserId,
                CreatedAt = now.AddHours(-4),
            };
            handovers.AddDocument(evidence);
            req.HandoverDocuments.Add(evidence);
        }

        return (vault, req, verification, execAssignment, cert);
    }

    [Fact]
    public async Task ApproveAsync_HappyPath_SignsEcdsaP256_AndStopsAtApprovedWithoutReleasing()
    {
        var (sut, handovers, verifications, vaults, assignments, notifRepo, audit, tx, emails, _, clock, storage, encryption, signingKeys) =
            CreateSut(verifierUserId: 101, coolingOffHours: 0);

        var (vault, req, verification, _, cert) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow);

        var approveStampApplied = false;
        tx.OnSaveChanges = () =>
        {
            if (!approveStampApplied && req.Status == HandoverRequestStatus.Approved)
            {
                approveStampApplied = true;
                req.ConcurrencyStamp = Guid.NewGuid();
            }
        };

        var result = await sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("Verified and approved", req.ConcurrencyStamp.ToString()));

        Assert.Equal("Approved", result.VerificationStatus);
        Assert.Equal("Approved", result.CaseStatus);
        Assert.Equal("UnderHandover", result.VaultStatus);
        Assert.Equal(0, result.GrantsCreated);
        Assert.Null(result.ReleasedAt);
        Assert.Equal(req.ConcurrencyStamp, result.Version);
        Assert.NotNull(result.Signature);

        // Verify real ECDSA P-256 signature with PublicKeyPem
        var key = Assert.Single(verifications.SigningKeys);
        Assert.True(signingKeys.VerifySignature(
            key.PublicKeyPem,
            result.Signature!.SignedPayload,
            result.Signature.SignatureData,
            result.Signature.SignedContentHash));

        // Legal approval stops at Approved; Executor must invoke release explicitly.
        Assert.Equal(HandoverRequestStatus.Approved, req.Status);
        Assert.Equal(VaultStatus.UnderHandover, vault.Status);
        Assert.Equal(LegalVerificationStatus.Approved, verification.Status);
        Assert.Empty(handovers.Cases);

        // Verify 1 status history row (Approved only)
        var history = Assert.Single(handovers.Histories);
        Assert.Equal(HandoverRequestStatus.Approved, history.ToStatus);

        // Verify audit entries (LegalApproved + LegalSigned only, not HandoverReleased)
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.LegalApproved && e.Result == AuditResults.Success);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.LegalSigned && e.Result == AuditResults.Success);
        Assert.DoesNotContain(audit.Entries, e => e.Action == AuditActions.HandoverReleased);

        // Notify Executor + Owner (2 in-app & 2 emails); Beneficiaries are NOT notified until Executor release
        Assert.Equal(2, notifRepo.Items.Count);
        Assert.DoesNotContain(notifRepo.Items, n => n.Type == "InheritanceGranted");
        Assert.Equal(2, emails.Enqueued.Count);
        Assert.Contains(System.Data.IsolationLevel.Serializable, tx.IsolationLevels);
        _ = cert;
    }

    [Fact]
    public async Task ApproveAsync_CoolingOffPositive_StaysApprovedWithoutCreatingGrants()
    {
        var (sut, handovers, verifications, vaults, assignments, _, _, _, _, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101, coolingOffHours: 24);

        var (vault, req, _, _, _) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow);

        var result = await sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("Approved pending cooling-off"));

        Assert.Equal("Approved", result.CaseStatus);
        Assert.Equal("UnderHandover", result.VaultStatus);
        Assert.Equal(0, result.GrantsCreated);
        Assert.Null(result.ReleasedAt);
        Assert.Empty(handovers.Cases);
        Assert.Equal(VaultStatus.UnderHandover, vault.Status);
    }

    [Fact]
    public async Task ApproveAsync_WithoutEvidenceDocument_Throws422EvidenceRequired_AndKeepsState()
    {
        var (sut, handovers, verifications, vaults, assignments, _, _, _, _, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101);

        var (_, req, verification, _, _) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow, withDeathCert: false);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("No evidence at all")));

        Assert.Equal("EVIDENCE_REQUIRED", ex.Code);
        Assert.Equal(HandoverRequestStatus.Pending_Legal, req.Status);
        Assert.Equal(LegalVerificationStatus.Pending, verification.Status);
    }

    [Fact]
    public async Task ApproveAsync_WithSupportingEvidenceButNoDeathCertificate_SucceedsAndSignsWithNullCertHash()
    {
        var (sut, handovers, verifications, vaults, assignments, _, _, _, _, _, clock, storage, encryption, signingKeys) =
            CreateSut(verifierUserId: 101);

        var (_, req, verification, _, _) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow,
            withDeathCert: false, withSupportingEvidence: true);

        var result = await sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("Approved without cert"));

        Assert.Equal("Approved", result.CaseStatus);
        Assert.Equal(LegalVerificationStatus.Approved, verification.Status);
        Assert.NotNull(result.Signature);
        var key = Assert.Single(verifications.SigningKeys);
        Assert.True(signingKeys.VerifySignature(
            key.PublicKeyPem,
            result.Signature!.SignedPayload,
            result.Signature.SignatureData,
            result.Signature.SignedContentHash));
        using var payload = System.Text.Json.JsonDocument.Parse(result.Signature.SignedPayload);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, payload.RootElement.GetProperty("deathCertificateSha256").ValueKind);
    }

    [Fact]
    public async Task ApproveAsync_NoActiveAllocations_Throws422CannotApprove()
    {
        var (sut, handovers, verifications, vaults, assignments, _, _, _, _, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101);

        var (_, req, _, _, _) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow, withAllocations: false);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("Trying without allocations")));

        Assert.Equal(LegalReviewService.CannotApproveCode, ex.Code);
        Assert.Equal(HandoverRequestStatus.Pending_Legal, req.Status);
    }

    [Theory]
    [InlineData(HandoverRequestStatus.Draft)]
    [InlineData(HandoverRequestStatus.Additional_Info)]
    [InlineData(HandoverRequestStatus.Approved)]
    [InlineData(HandoverRequestStatus.Rejected)]
    public async Task ApproveAsync_WrongCaseState_Throws409InvalidState(HandoverRequestStatus status)
    {
        var (sut, handovers, verifications, vaults, assignments, _, _, _, _, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101);

        var (_, req, _, _, _) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow);
        req.Status = status;

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("Approve")));

        Assert.Equal(LegalReviewService.InvalidStateCode, ex.Code);
    }

    [Fact]
    public async Task DecisionAndVerifyAndDownload_ByUnassignedVerifier_Throws404AndRecordsDeniedAudit()
    {
        var (sut, handovers, verifications, vaults, assignments, _, audit, _, _, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 999);

        var (_, req, _, _, cert) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow, verifierId: 101);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("IDOR")));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            sut.RejectAsync(req.RequestId, new RejectCaseRequest("IDOR")));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            sut.RequestAdditionalInfoAsync(req.RequestId, new RequestAdditionalInfoRequest("IDOR")));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            sut.VerifyDocumentSignatureAsync(req.RequestId, cert.HandoverDocumentId));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            sut.DownloadDocumentAsync(req.RequestId, cert.HandoverDocumentId));

        Assert.Equal(5, audit.Entries.Count(e => e.UserId == 999 && e.Result == AuditResults.Denied && e.EntityId == req.RequestId));
    }

    [Fact]
    public async Task PreviousRoundVerifier_CanViewDetail_ButCannotDecideCurrentRound()
    {
        var (sut, handovers, verifications, vaults, assignments, _, audit, _, _, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101);

        var (_, req, round1, _, cert) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow, verifierId: 101);
        round1.Status = LegalVerificationStatus.Additional_Info;
        round1.ReviewedAt = clock.UtcNow.AddHours(-2);

        var round2 = new LegalVerification
        {
            RequestId = req.RequestId,
            VerifierId = 102,
            Round = 2,
            Status = LegalVerificationStatus.Pending,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            CandidatePoolSize = 1,
            SubmittedAt = clock.UtcNow.AddHours(-1),
            Request = req,
            Verifier = new User { UserId = 102, FullName = "Verifier Two", Email = "v102@test.dev" },
        };
        verifications.Add(round2);
        req.LegalVerifications.Add(round2);

        // Assigned in round 1 => can read detail, documents, and verify signature
        var detail = await sut.GetCaseDetailAsync(req.RequestId);
        Assert.False(detail.CanDecide);
        Assert.Equal(2, detail.CurrentRound);
        Assert.Single(await sut.GetDocumentsAsync(req.RequestId));
        var verified = await sut.VerifyDocumentSignatureAsync(req.RequestId, cert.HandoverDocumentId);
        Assert.True(verified.Valid);

        // Cannot decide round 2 assigned to verifier 102
        await Assert.ThrowsAsync<NotFoundException>(() =>
            sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("Steal round 2")));
        Assert.Contains(audit.Entries, e => e.UserId == 101 && e.Action == AuditActions.LegalApproved && e.Result == AuditResults.Denied);
    }

    [Fact]
    public async Task ApproveAsync_StaleVersion_Throws409ConcurrencyConflict_WithoutRetrying()
    {
        var (sut, handovers, verifications, vaults, assignments, _, _, tx, _, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101);

        var (_, req, _, _, _) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow);

        var staleVersion = Guid.NewGuid().ToString();
        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("Approve", staleVersion)));

        Assert.Equal("CONCURRENCY_CONFLICT", ex.Code);
        Assert.Single(tx.IsolationLevels);
    }

    [Fact]
    public async Task RejectAsync_TransitionsToRejected_RestoresVaultActive_AndKeepsExecutorAssignmentActive()
    {
        var (sut, handovers, verifications, vaults, assignments, notifRepo, audit, _, emails, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101);

        var (vault, req, verification, execAssignment, _) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow);

        var result = await sut.RejectAsync(req.RequestId, new RejectCaseRequest("Forged certificate"));

        Assert.Equal("Rejected", result.VerificationStatus);
        Assert.Equal("Rejected", result.CaseStatus);
        Assert.Equal("Active", result.VaultStatus);
        Assert.Equal(HandoverRequestStatus.Rejected, req.Status);
        Assert.Equal(VaultStatus.Active, vault.Status);
        Assert.Equal(ExecutorAssignmentStatus.Active, execAssignment.Status);
        Assert.Equal(LegalVerificationStatus.Rejected, verification.Status);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.LegalRejected && e.Result == AuditResults.Success);
        Assert.Contains(notifRepo.Items, n => n.UserId == 20 && n.Type == "LegalRejected");
        Assert.Contains(notifRepo.Items, n => n.UserId == 10 && n.Type == "LegalRejected");
        Assert.Equal(2, emails.Enqueued.Count);
    }

    [Fact]
    public async Task RequestAdditionalInfoAsync_TransitionsToAdditionalInfo_AndNotifiesExecutor()
    {
        var (sut, handovers, verifications, vaults, assignments, notifRepo, audit, _, emails, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101);

        var (vault, req, verification, _, _) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow);

        var result = await sut.RequestAdditionalInfoAsync(req.RequestId, new RequestAdditionalInfoRequest("Please attach notarized translation"));

        Assert.Equal("Additional_Info", result.VerificationStatus);
        Assert.Equal("Additional_Info", result.CaseStatus);
        Assert.Equal(VaultStatus.UnderHandover, vault.Status);
        Assert.Equal(LegalVerificationStatus.Additional_Info, verification.Status);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.LegalAdditionalInfoRequested && e.Result == AuditResults.Success);
        Assert.Single(notifRepo.Items, n => n.UserId == 20 && n.Type == "LegalAdditionalInfoRequested");
        Assert.Single(emails.Enqueued);
    }

    [Fact]
    public async Task VerifyDocumentSignatureAndDownload_DecryptsPersistsAndReturnsLastSignatureVerification()
    {
        var (sut, handovers, verifications, vaults, assignments, _, audit, _, _, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101);

        var (_, req, _, _, cert) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow);

        var detailBefore = await sut.GetCaseDetailAsync(req.RequestId);
        Assert.Null(Assert.Single(detailBefore.Documents).LastSignatureVerification);
        var listBefore = await sut.GetDocumentsAsync(req.RequestId);
        Assert.Null(Assert.Single(listBefore).LastSignatureVerification);

        var verifyResult = await sut.VerifyDocumentSignatureAsync(req.RequestId, cert.HandoverDocumentId);
        Assert.True(verifyResult.Valid);
        Assert.Equal(MockSignatureService.ProviderName, verifyResult.Provider);

        var detailAfter = await sut.GetCaseDetailAsync(req.RequestId);
        var docFromDetail = Assert.Single(detailAfter.Documents);
        Assert.Equal(verifyResult, docFromDetail.LastSignatureVerification);

        var listAfter = await sut.GetDocumentsAsync(req.RequestId);
        var docFromList = Assert.Single(listAfter);
        Assert.Equal(verifyResult, docFromList.LastSignatureVerification);

        var download = await sut.DownloadDocumentAsync(req.RequestId, cert.HandoverDocumentId);
        Assert.Equal("death-cert.pdf", download.FileName);
        Assert.Equal("application/pdf", download.ContentType);
        Assert.Equal(cert.SizeBytes, download.Content.LongLength);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverDocumentDownloaded && e.Result == AuditResults.Success);
    }

    [Fact]
    public async Task GetAssignedCasesAndHistory_FilterAndPaginateCorrectly()
    {
        var (sut, handovers, verifications, vaults, assignments, _, _, _, _, _, clock, storage, encryption, _) =
            CreateSut(verifierUserId: 101);

        var (_, req, _, _, _) = SeedPendingLegalCase(
            vaults, handovers, verifications, assignments, storage, encryption, clock.UtcNow);

        // Before decision: 1 pending case, 0 history items
        var assigned = await sut.GetAssignedCasesAsync("Pending_Legal", 1, 20);
        Assert.Single(assigned.Items);
        Assert.Equal(req.RequestId, assigned.Items[0].CaseId);

        var emptyHistory = await sut.GetHistoryAsync(null, 1, 20);
        Assert.Empty(emptyHistory.Items);

        // Approve -> appears in history with Approved decision and DigitalSignature
        await sut.ApproveAsync(req.RequestId, new ApproveCaseRequest("All good"));

        var history = await sut.GetHistoryAsync("Approved", 1, 20);
        var item = Assert.Single(history.Items);
        Assert.Equal(req.RequestId, item.CaseId);
        Assert.Equal("Approved", item.Decision);
        Assert.Equal("Approved", item.CaseStatus);
        Assert.NotNull(item.Signature);

        var rejectedHistory = await sut.GetHistoryAsync("Rejected", 1, 20);
        Assert.Empty(rejectedHistory.Items);

        await Assert.ThrowsAsync<ValidationException>(() => sut.GetHistoryAsync("Pending", 1, 20));
        await Assert.ThrowsAsync<ValidationException>(() => sut.GetAssignedCasesAsync("Bogus", 1, 20));
    }
}
