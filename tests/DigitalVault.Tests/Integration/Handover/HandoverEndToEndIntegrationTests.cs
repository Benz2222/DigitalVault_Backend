using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>
/// Full HTTP end-to-end happy path for the handover lifecycle against PostgreSQL:
/// Active vault -> Owner queries eligible executors & nominates Executor -> Executor accepts -> Open case (ExecutorReport)
/// -> Upload death certificate (STORED_FILES + magic bytes + supersede) -> Submit -> Legal verify-signature (mock)
/// + EXE-5 conversation -> Approve (real ECDSA P-256, stops at Approved) -> Executor release (HANDOVER_CASES In_Progress) -> Beneficiary receipt (BEN-4)
/// -> Executor completes manually (Completed & Vault Closed) -> Timeline & Audit logs.
/// </summary>
public sealed class HandoverEndToEndIntegrationTests : HandoverIntegrationTestBase
{
    [Fact]
    public async Task Given_ActiveVault_When_FullHandoverLifecycleExecutedOverHttp_Then_CompletesClosesVaultAndAuditsEverything()
    {
        // 1. Seed accounts & Active vault with 60% / 40% beneficiary allocations
        var (owner, ownerToken) = await SeedAndLoginAsync("Nguyen Van An", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Le Hoang Cuong", "executor", RoleNames.Executor);
        var (verifier, verifierToken) = await SeedAndLoginAsync("Vo Thi Lan", "verifier", RoleNames.LegalVerifier);
        var (ben1, ben1Token) = await SeedAndLoginAsync("Hoang Gia Huy", "ben1", RoleNames.Beneficiary);
        var (ben2, ben2Token) = await SeedAndLoginAsync("Bui Thanh Thao", "ben2", RoleNames.Beneficiary);
        var (_, adminToken) = await SeedAndLoginAsync("System Admin", "admin", RoleNames.Admin);

        var vault = await SeedVaultAsync(
            owner.UserId,
            "An Primary Vault",
            [(ben1.UserId, 60.00m), (ben2.UserId, 40.00m)],
            VaultStatus.Active,
            vaultInstructions: "Deliver hardware wallet seal to beneficiaries.",
            assetInstructions: "Unlock safe box #42.");

        // 2. Owner queries eligible executors and nominates Executor
        var eligibleResp = await GetAsync($"/api/v1/owner/executors/eligible?vaultId={vault.VaultId}", ownerToken);
        Assert.Equal(HttpStatusCode.OK, eligibleResp.StatusCode);
        var eligibleJson = await JsonAsync(eligibleResp);
        Assert.Equal(1, eligibleJson.GetProperty("totalCount").GetInt32());
        var firstCandidate = eligibleJson.GetProperty("items")[0];
        Assert.Equal(executor.UserId, firstCandidate.GetProperty("userId").GetInt32());
        Assert.False(firstCandidate.TryGetProperty("email", out _));

        var nominateResp = await PutJsonAsync(
            $"/api/v1/vaults/{vault.VaultId}/executor",
            new { executorUserId = executor.UserId },
            ownerToken);
        Assert.Equal(HttpStatusCode.OK, nominateResp.StatusCode);
        var nominated = await JsonAsync(nominateResp);
        Assert.Equal("Pending", nominated.GetProperty("status").GetString());
        Assert.Equal("OwnerNominated", nominated.GetProperty("assignmentMethod").GetString());
        Assert.Equal(executor.UserId, nominated.GetProperty("executorId").GetInt32());
        var assignmentId = nominated.GetProperty("assignmentId").GetInt32();

        await WithDbAsync(async db =>
        {
            var assignment = await db.ExecutorAssignments.SingleAsync(a => a.ExecutorAssignmentId == assignmentId);
            Assert.Equal(ExecutorAssignmentMethod.OwnerNominated, assignment.AssignmentMethod);
        });

        // 3. Executor lists & accepts assignment
        var myAssignmentsResp = await GetAsync("/api/v1/executor/assignments?status=Pending", executorToken);
        Assert.Equal(HttpStatusCode.OK, myAssignmentsResp.StatusCode);
        var myAssignments = await JsonAsync(myAssignmentsResp);
        Assert.Equal(1, myAssignments.GetProperty("totalCount").GetInt32());

        var acceptAssignResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, executorToken);
        Assert.Equal(HttpStatusCode.OK, acceptAssignResp.StatusCode);
        var acceptedAssign = await JsonAsync(acceptAssignResp);
        Assert.Equal("Active", acceptedAssign.GetProperty("status").GetString());

        // 4. Executor opens handover case (ExecutorReport)
        var openResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, executorToken);
        Assert.Equal(HttpStatusCode.Created, openResp.StatusCode);
        Assert.NotNull(openResp.Headers.Location);
        var openedCase = await JsonAsync(openResp);
        var caseId = openedCase.GetProperty("caseId").GetInt32();
        Assert.Equal("Draft", openedCase.GetProperty("status").GetString());
        Assert.Equal("ExecutorReport", openedCase.GetProperty("requestType").GetString());

        // Verify Beneficiaries are NOT notified at case-open stage; Owner IS notified
        await WithDbAsync(async db =>
        {
            var dbVault = await db.DigitalVaults.SingleAsync(v => v.VaultId == vault.VaultId);
            Assert.Equal(VaultStatus.UnderHandover, dbVault.Status);
            Assert.False(await db.Notifications.AnyAsync(n => n.UserId == ben1.UserId || n.UserId == ben2.UserId));
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == owner.UserId && n.Type == "HandoverOpened"));
        });

        // Executor reads case detail (decrypted instructions, no asset secret payload)
        var execDetailResp = await GetAsync($"/api/v1/executor/cases/{caseId}", executorToken);
        Assert.Equal(HttpStatusCode.OK, execDetailResp.StatusCode);
        var execDetail = await JsonAsync(execDetailResp);
        Assert.Equal("Deliver hardware wallet seal to beneficiaries.", execDetail.GetProperty("vaultHandoverInstructions").GetString());
        Assert.Equal("Unlock safe box #42.", execDetail.GetProperty("assets")[0].GetProperty("handoverInstructions").GetString());

        // 5. Executor uploads Death Certificate (PDF magic bytes) twice -> 1st superseded, plus PNG SupportingEvidence
        var firstPdf = CreateSamplePdfBytes("first-cert");
        var uploadCert1Resp = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate",
            firstPdf,
            "death-cert-v1.pdf",
            "application/pdf",
            executorToken);
        Assert.Equal(HttpStatusCode.Created, uploadCert1Resp.StatusCode);
        var cert1Dto = await JsonAsync(uploadCert1Resp);
        var cert1Id = cert1Dto.GetProperty("documentId").GetInt32();

        var finalPdf = CreateSamplePdfBytes("official-death-certificate");
        var uploadCert2Resp = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate",
            finalPdf,
            "death-cert-final.pdf",
            "application/pdf",
            executorToken);
        Assert.Equal(HttpStatusCode.Created, uploadCert2Resp.StatusCode);
        var cert2Dto = await JsonAsync(uploadCert2Resp);
        var cert2Id = cert2Dto.GetProperty("documentId").GetInt32();
        Assert.Equal("DeathCertificate", cert2Dto.GetProperty("documentType").GetString());
        Assert.Equal("Active", cert2Dto.GetProperty("status").GetString());

        var pngBytes = CreateSamplePngBytes();
        var uploadSupportResp = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/documents",
            pngBytes,
            "hospital-note.png",
            "image/png",
            executorToken,
            new Dictionary<string, string> { ["documentType"] = "SupportingEvidence" });
        Assert.Equal(HttpStatusCode.Created, uploadSupportResp.StatusCode);

        // Executor lists & downloads decrypted death certificate
        var listDocsResp = await GetAsync($"/api/v1/executor/cases/{caseId}/documents", executorToken);
        Assert.Equal(HttpStatusCode.OK, listDocsResp.StatusCode);
        var docsJson = await JsonAsync(listDocsResp);
        Assert.Equal(3, docsJson.GetArrayLength());

        var downloadResp = await GetAsync($"/api/v1/executor/cases/{caseId}/documents/{cert2Id}/content", executorToken);
        Assert.Equal(HttpStatusCode.OK, downloadResp.StatusCode);
        Assert.Equal(finalPdf, await downloadResp.Content.ReadAsByteArrayAsync());

        await WithDbAsync(async db =>
        {
            var doc1 = await db.HandoverDocuments.SingleAsync(d => d.HandoverDocumentId == cert1Id);
            Assert.Equal(HandoverDocumentStatus.Superseded, doc1.Status);
        });

        // 6. Executor submits for legal review -> LegalVerifier randomly assigned
        var submitResp = await PostJsonAsync(
            $"/api/v1/executor/cases/{caseId}/submit",
            new { note = "Submitted official death certificate and hospital note." },
            executorToken);
        Assert.Equal(HttpStatusCode.OK, submitResp.StatusCode);
        var submitted = await JsonAsync(submitResp);
        Assert.Equal("Pending_Legal", submitted.GetProperty("status").GetString());

        // LegalVerifier lists & views detail (no secret)
        var legalListResp = await GetAsync("/api/v1/legal/cases?status=Pending_Legal", verifierToken);
        Assert.Equal(HttpStatusCode.OK, legalListResp.StatusCode);
        var legalList = await JsonAsync(legalListResp);
        Assert.Equal(1, legalList.GetProperty("totalCount").GetInt32());

        var legalDetailResp = await GetAsync($"/api/v1/legal/cases/{caseId}", verifierToken);
        Assert.Equal(HttpStatusCode.OK, legalDetailResp.StatusCode);
        var legalDetail = await JsonAsync(legalDetailResp);
        Assert.True(legalDetail.GetProperty("canDecide").GetBoolean());
        var caseVersion = legalDetail.GetProperty("version").GetString()!;

        // 7. EXE-5 Conversation between Executor and LegalVerifier
        var sendTextResp = await PostJsonAsync(
            $"/api/v1/handover-cases/{caseId}/conversation/messages",
            new { content = "Please verify attached death certificate." },
            executorToken);
        Assert.Equal(HttpStatusCode.Created, sendTextResp.StatusCode);
        var sentText = await JsonAsync(sendTextResp);
        Assert.Equal("Text", sentText.GetProperty("messageType").GetString());
        Assert.Equal("Executor", sentText.GetProperty("senderRole").GetString());

        var verifierReadResp = await PostJsonAsync($"/api/v1/handover-cases/{caseId}/conversation/read", null, verifierToken);
        Assert.Equal(HttpStatusCode.OK, verifierReadResp.StatusCode);
        Assert.Equal(1, (await JsonAsync(verifierReadResp)).GetProperty("markedCount").GetInt32());

        var replyPdf = CreateSamplePdfBytes("verifier-note");
        var verifierReplyResp = await PostMultipartFileAsync(
            $"/api/v1/handover-cases/{caseId}/conversation/messages",
            replyPdf,
            "verification-memo.pdf",
            "application/pdf",
            verifierToken,
            new Dictionary<string, string> { ["content"] = "Document verified, attaching memo." });
        Assert.Equal(HttpStatusCode.Created, verifierReplyResp.StatusCode);
        var replyDto = await JsonAsync(verifierReplyResp);
        Assert.Equal("TextWithAttachment", replyDto.GetProperty("messageType").GetString());
        Assert.Equal("LegalVerifier", replyDto.GetProperty("senderRole").GetString());
        Assert.Equal("verification-memo.pdf", replyDto.GetProperty("attachment").GetProperty("fileName").GetString());

        var messagesResp = await GetAsync($"/api/v1/handover-cases/{caseId}/conversation/messages?page=1&pageSize=10", executorToken);
        Assert.Equal(HttpStatusCode.OK, messagesResp.StatusCode);
        Assert.Equal(2, (await JsonAsync(messagesResp)).GetProperty("totalCount").GetInt32());

        // 8. LegalVerifier runs mock signature verification (LEG-2)
        var verifySigResp = await PostJsonAsync(
            $"/api/v1/legal/cases/{caseId}/documents/{cert2Id}/verify-signature",
            null,
            verifierToken);
        Assert.Equal(HttpStatusCode.OK, verifySigResp.StatusCode);
        var verifySig = await JsonAsync(verifySigResp);
        Assert.True(verifySig.GetProperty("valid").GetBoolean());
        Assert.Equal(MockSignatureService.ProviderName, verifySig.GetProperty("provider").GetString());
        Assert.Equal(MockSignatureService.DefaultAlgorithm, verifySig.GetProperty("algorithm").GetString());

        // Persisted lastSignatureVerification is returned in both case detail and documents list
        var legalDetailAfterVerify = await JsonAsync(await GetAsync($"/api/v1/legal/cases/{caseId}", verifierToken));
        var certInDetail = legalDetailAfterVerify.GetProperty("documents").EnumerateArray()
            .Single(d => d.GetProperty("documentId").GetInt32() == cert2Id);
        var lastSigInDetail = certInDetail.GetProperty("lastSignatureVerification");
        Assert.True(lastSigInDetail.GetProperty("valid").GetBoolean());
        Assert.Equal(MockSignatureService.ProviderName, lastSigInDetail.GetProperty("provider").GetString());

        var legalDocsAfterVerify = await JsonAsync(await GetAsync($"/api/v1/legal/cases/{caseId}/documents", verifierToken));
        var certInList = legalDocsAfterVerify.EnumerateArray()
            .Single(d => d.GetProperty("documentId").GetInt32() == cert2Id);
        var lastSigInList = certInList.GetProperty("lastSignatureVerification");
        Assert.True(lastSigInList.GetProperty("valid").GetBoolean());
        Assert.Equal(MockSignatureService.DefaultAlgorithm, lastSigInList.GetProperty("algorithm").GetString());

        // 9. LegalVerifier approves (LEG-3 real ECDSA P-256 signing; stops at Approved until Executor releases)
        var approveResp = await PostJsonAsync(
            $"/api/v1/legal/cases/{caseId}/approve",
            new { comment = "Death certificate verified and approved.", version = caseVersion },
            verifierToken);
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);
        var approved = await JsonAsync(approveResp);
        Assert.Equal("Approved", approved.GetProperty("verificationStatus").GetString());
        Assert.Equal("Approved", approved.GetProperty("caseStatus").GetString());
        Assert.Equal("UnderHandover", approved.GetProperty("vaultStatus").GetString());
        Assert.Equal(0, approved.GetProperty("grantsCreated").GetInt32());

        var sigJson = approved.GetProperty("signature");
        Assert.Equal("EcdsaP256Sha256", sigJson.GetProperty("algorithm").GetString());
        Assert.Equal("Valid", sigJson.GetProperty("status").GetString());
        var signedPayload = sigJson.GetProperty("signedPayload").GetString()!;
        var signatureData = sigJson.GetProperty("signatureData").GetString()!;
        var signedHash = sigJson.GetProperty("signedContentHash").GetString()!;

        // Verify real ECDSA P-256 signature cryptographically against stored public key PEM
        await WithDbAsync(async db =>
        {
            var key = await db.SigningKeys.SingleAsync(k => k.UserId == verifier.UserId && k.Status == SigningKeyStatus.Active);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(key.PublicKeyPem);
            var payloadBytes = Encoding.UTF8.GetBytes(signedPayload);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(payloadBytes)), signedHash);
            Assert.True(ecdsa.VerifyData(payloadBytes, Convert.FromBase64String(signatureData), HashAlgorithmName.SHA256));

            Assert.Empty(await db.HandoverCases.Where(c => c.RequestId == caseId).ToListAsync());
        });

        // LegalVerifier history shows the approved record (LEG-4)
        var legalHistoryResp = await GetAsync("/api/v1/legal/history?decision=Approved", verifierToken);
        Assert.Equal(HttpStatusCode.OK, legalHistoryResp.StatusCode);
        Assert.Equal(1, (await JsonAsync(legalHistoryResp)).GetProperty("totalCount").GetInt32());

        // 9b. Executor releases access grants to beneficiaries (Approved -> In_Progress, Vault -> Released)
        var releaseResp = await PostJsonAsync(
            $"/api/v1/executor/cases/{caseId}/release",
            new { note = "Releasing vault access grants to beneficiaries." },
            executorToken);
        Assert.Equal(HttpStatusCode.OK, releaseResp.StatusCode);
        var released = await JsonAsync(releaseResp);
        Assert.Equal("In_Progress", released.GetProperty("status").GetString());

        await WithDbAsync(async db =>
        {
            var dbVault = await db.DigitalVaults.SingleAsync(v => v.VaultId == vault.VaultId);
            Assert.Equal(VaultStatus.Released, dbVault.Status);

            var grants = await db.HandoverCases.Where(c => c.RequestId == caseId).ToListAsync();
            Assert.Equal(2, grants.Count);
            Assert.All(grants, g => Assert.Equal(HandoverCaseStatus.In_Progress, g.Status));
        });

        // 10. Beneficiary receipt (BEN-4): Ben1 confirms -> still In_Progress; Ben2 confirms -> auto Completed + Vault.Closed
        var grantMap = await WithDbAsync(db =>
            db.HandoverCases
                .Where(c => c.RequestId == caseId)
                .Select(c => new { c.HandoverId, c.Assignment.BeneficiaryId })
                .ToDictionaryAsync(x => x.BeneficiaryId, x => x.HandoverId));

        var receipt1Resp = await PostJsonAsync(
            $"/api/v1/beneficiary/inheritances/{grantMap[ben1.UserId]}/receipt",
            new { note = "Received 60% allocation." },
            ben1Token);
        Assert.Equal(HttpStatusCode.OK, receipt1Resp.StatusCode);
        var receipt1 = await JsonAsync(receipt1Resp);
        Assert.Equal("Received", receipt1.GetProperty("grantStatus").GetString());
        Assert.Equal("In_Progress", receipt1.GetProperty("requestStatus").GetString());
        Assert.False(receipt1.GetProperty("requestAutoCompleted").GetBoolean());

        var receipt2Resp = await PostJsonAsync(
            $"/api/v1/beneficiary/inheritances/{grantMap[ben2.UserId]}/receipt",
            new { note = "Received 40% allocation." },
            ben2Token);
        Assert.Equal(HttpStatusCode.OK, receipt2Resp.StatusCode);
        var receipt2 = await JsonAsync(receipt2Resp);
        Assert.Equal("Received", receipt2.GetProperty("grantStatus").GetString());
        Assert.Equal("In_Progress", receipt2.GetProperty("requestStatus").GetString());
        Assert.False(receipt2.GetProperty("requestAutoCompleted").GetBoolean());

        // Receipts never close the vault by themselves.
        await WithDbAsync(async db =>
        {
            Assert.Equal(VaultStatus.Released, (await db.DigitalVaults.SingleAsync(v => v.VaultId == vault.VaultId)).Status);
            Assert.Equal(HandoverRequestStatus.In_Progress, (await db.HandoverRequests.SingleAsync(r => r.RequestId == caseId)).Status);
        });

        // 10b. Executor completes the handover manually -> Completed + Vault.Closed + assignment Completed
        var completeResp = await PostJsonAsync(
            $"/api/v1/executor/cases/{caseId}/complete",
            new { note = "All beneficiaries confirmed." },
            executorToken);
        Assert.Equal(HttpStatusCode.OK, completeResp.StatusCode);
        Assert.Equal("Completed", (await JsonAsync(completeResp)).GetProperty("status").GetString());

        // Verify final DB state of vault, assignment, and receipts
        await WithDbAsync(async db =>
        {
            var dbVault = await db.DigitalVaults.SingleAsync(v => v.VaultId == vault.VaultId);
            Assert.Equal(VaultStatus.Closed, dbVault.Status);

            var dbAssign = await db.ExecutorAssignments.SingleAsync(a => a.ExecutorAssignmentId == assignmentId);
            Assert.Equal(ExecutorAssignmentStatus.Completed, dbAssign.Status);

            var dbReq = await db.HandoverRequests.SingleAsync(r => r.RequestId == caseId);
            Assert.Equal(HandoverRequestStatus.Completed, dbReq.Status);
            Assert.NotNull(dbReq.CompletedAt);

            Assert.Equal(2, await db.BeneficiaryReceipts.CountAsync());
        });

        // 11. Timeline: Owner sees masked LegalVerifier name; Admin & Executor see full names
        var ownerTimelineResp = await GetAsync($"/api/v1/handover-cases/{caseId}/timeline", ownerToken);
        Assert.Equal(HttpStatusCode.OK, ownerTimelineResp.StatusCode);
        var ownerTimeline = await JsonAsync(ownerTimelineResp);
        Assert.Equal(5, ownerTimeline.GetArrayLength()); // Open -> Submit -> Approve -> Release -> Complete
        var approveHistoryForOwner = ownerTimeline.EnumerateArray()
            .Single(e => e.GetProperty("action").GetString() == "VerifierApprove");
        Assert.Equal("LegalVerifier", approveHistoryForOwner.GetProperty("actorRole").GetString());
        Assert.True(approveHistoryForOwner.GetProperty("actorName").ValueKind == JsonValueKind.Null);

        var adminTimelineResp = await GetAsync($"/api/v1/handover-cases/{caseId}/timeline", adminToken);
        Assert.Equal(HttpStatusCode.OK, adminTimelineResp.StatusCode);
        var adminTimeline = await JsonAsync(adminTimelineResp);
        var approveHistoryForAdmin = adminTimeline.EnumerateArray()
            .Single(e => e.GetProperty("action").GetString() == "VerifierApprove");
        Assert.Equal("Vo Thi Lan", approveHistoryForAdmin.GetProperty("actorName").GetString());

        // 12. EXE-5 Conversation is read-only after Completed
        var readAfterCompleteResp = await GetAsync($"/api/v1/handover-cases/{caseId}/conversation/messages", executorToken);
        Assert.Equal(HttpStatusCode.OK, readAfterCompleteResp.StatusCode);

        var sendAfterCompleteResp = await PostJsonAsync(
            $"/api/v1/handover-cases/{caseId}/conversation/messages",
            new { content = "Late message" },
            executorToken);
        await AssertProblemAsync(sendAfterCompleteResp, 409, "CONVERSATION_READ_ONLY");

        // 13. Audit logs recorded every milestone
        var auditActions = await WithDbAsync(db =>
            db.AuditLogs.Where(a => a.Result == AuditResults.Success).Select(a => a.Action).ToListAsync());

        string[] expectedActions =
        [
            AuditActions.ExecutorNominated,
            AuditActions.ExecutorAccepted,
            AuditActions.HandoverOpened,
            AuditActions.HandoverDeathCertificateUploaded,
            AuditActions.HandoverDocumentUploaded,
            AuditActions.HandoverDocumentDownloaded,
            AuditActions.HandoverSubmitted,
            AuditActions.LegalVerifierAssigned,
            AuditActions.HandoverMessageSent,
            "Legal.DocumentSignatureVerified",
            AuditActions.LegalApproved,
            AuditActions.LegalSigned,
            AuditActions.HandoverReleased,
            AuditActions.BeneficiaryReceiptConfirmed,
            AuditActions.HandoverCompleted,
            AuditActions.VaultClosed,
        ];

        foreach (var expected in expectedActions)
        {
            Assert.Contains(expected, auditActions);
        }
    }

    [Fact]
    public async Task Given_OnlySupportingEvidence_When_ExecutorSubmitsLegalApprovesAndReleases_Then_Succeeds()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner NoCert", "ownernocert", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Exec NoCert", "execnocert", RoleNames.Executor);
        var (_, verifierToken) = await SeedAndLoginAsync("Verifier NoCert", "vernocert", RoleNames.LegalVerifier);
        var (ben, _) = await SeedAndLoginAsync("Ben NoCert", "bennocert", RoleNames.Beneficiary);

        var vault = await SeedVaultAsync(owner.UserId, "Living Handover Vault", [(ben.UserId, 100.00m)]);

        var nominateResp = await PutJsonAsync(
            $"/api/v1/vaults/{vault.VaultId}/executor",
            new { executorUserId = executor.UserId },
            ownerToken);
        Assert.Equal(HttpStatusCode.OK, nominateResp.StatusCode);
        var assignmentId = (await JsonAsync(nominateResp)).GetProperty("assignmentId").GetInt32();

        Assert.Equal(HttpStatusCode.OK,
            (await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, executorToken)).StatusCode);

        var openResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, executorToken);
        Assert.Equal(HttpStatusCode.Created, openResp.StatusCode);
        var caseId = (await JsonAsync(openResp)).GetProperty("caseId").GetInt32();

        // No document at all: submit is refused and the case stays Draft
        var refused = await PostJsonAsync($"/api/v1/executor/cases/{caseId}/submit", new { note = "Nothing uploaded." }, executorToken);
        await AssertProblemAsync(refused, 422, "EVIDENCE_REQUIRED");
        await WithDbAsync(async db => Assert.Equal(
            HandoverRequestStatus.Draft, (await db.HandoverRequests.SingleAsync(r => r.RequestId == caseId)).Status));

        // SupportingEvidence alone (no DeathCertificate) is enough
        var evidence = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/documents", CreateSamplePngBytes(), "note.png", "image/png", executorToken,
            new Dictionary<string, string> { ["documentType"] = "SupportingEvidence" });
        Assert.Equal(HttpStatusCode.Created, evidence.StatusCode);

        var submitResp = await PostJsonAsync(
            $"/api/v1/executor/cases/{caseId}/submit",
            new { note = "Owner authorized handover without death certificate." },
            executorToken);
        Assert.Equal(HttpStatusCode.OK, submitResp.StatusCode);
        Assert.Equal("Pending_Legal", (await JsonAsync(submitResp)).GetProperty("status").GetString());

        var legalDetail = await JsonAsync(await GetAsync($"/api/v1/legal/cases/{caseId}", verifierToken));
        var version = legalDetail.GetProperty("version").GetString();

        var approveResp = await PostJsonAsync(
            $"/api/v1/legal/cases/{caseId}/approve",
            new { comment = "Approved without death certificate.", version },
            verifierToken);
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);
        var approved = await JsonAsync(approveResp);
        Assert.Equal("Approved", approved.GetProperty("caseStatus").GetString());
        using var payload = System.Text.Json.JsonDocument.Parse(approved.GetProperty("signature").GetProperty("signedPayload").GetString()!);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, payload.RootElement.GetProperty("deathCertificateSha256").ValueKind);

        var releaseResp = await PostJsonAsync(
            $"/api/v1/executor/cases/{caseId}/release",
            new { note = "Release grants without death certificate." },
            executorToken);
        Assert.Equal(HttpStatusCode.OK, releaseResp.StatusCode);
        Assert.Equal("In_Progress", (await JsonAsync(releaseResp)).GetProperty("status").GetString());
    }
}
