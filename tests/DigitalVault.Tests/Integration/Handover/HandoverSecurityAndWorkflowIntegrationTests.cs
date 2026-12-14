using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>
/// Integration tests for Handover security, RBAC (401/403), IDOR (404 + Denied audit), workflow branches
/// (request-info/resubmit, reject, owner halt with step-up OTP, decline & 7-day timeout random replacement),
/// file upload validation (415/413), and parallel decision concurrency conflicts (409).
/// </summary>
public sealed class HandoverSecurityAndWorkflowIntegrationTests : HandoverIntegrationTestBase
{
    private async Task<(int VaultId, int AssignmentId, int CaseId, int DeathCertId, int VerifierId)> SetupPendingLegalCaseAsync(
        User owner,
        string ownerToken,
        User executor,
        string executorToken,
        User beneficiary)
    {
        var vault = await SeedVaultAsync(owner.UserId, "Workflow Vault", [(beneficiary.UserId, 100.00m)]);

        var nomResp = await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = executor.UserId }, ownerToken);
        Assert.Equal(HttpStatusCode.OK, nomResp.StatusCode);
        var assignmentId = (await JsonAsync(nomResp)).GetProperty("assignmentId").GetInt32();

        var accResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, executorToken);
        Assert.Equal(HttpStatusCode.OK, accResp.StatusCode);

        var openResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, executorToken);
        Assert.Equal(HttpStatusCode.Created, openResp.StatusCode);
        var caseId = (await JsonAsync(openResp)).GetProperty("caseId").GetInt32();

        var pdf = CreateSamplePdfBytes("death-cert");
        var certResp = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate",
            pdf,
            "death-cert.pdf",
            "application/pdf",
            executorToken);
        Assert.Equal(HttpStatusCode.Created, certResp.StatusCode);
        var deathCertId = (await JsonAsync(certResp)).GetProperty("documentId").GetInt32();

        var subResp = await PostJsonAsync($"/api/v1/executor/cases/{caseId}/submit", new { note = "Initial submit" }, executorToken);
        Assert.Equal(HttpStatusCode.OK, subResp.StatusCode);

        var verifierId = await WithDbAsync(db =>
            db.LegalVerifications
                .Where(v => v.RequestId == caseId && v.Status == LegalVerificationStatus.Pending)
                .Select(v => v.VerifierId)
                .SingleAsync());

        return (vault.VaultId, assignmentId, caseId, deathCertId, verifierId);
    }

    [Fact]
    public async Task Rbac_UnauthenticatedReturns401_AndWrongRolesReturn403()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner 1", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Exec 1", "exec", RoleNames.Executor);
        var (_, verifierToken) = await SeedAndLoginAsync("Verifier 1", "ver", RoleNames.LegalVerifier);
        var (beneficiary, benToken) = await SeedAndLoginAsync("Ben 1", "ben", RoleNames.Beneficiary);

        var (vaultId, _, caseId, certId, _) = await SetupPendingLegalCaseAsync(owner, ownerToken, executor, executorToken, beneficiary);

        // 401 Unauthenticated
        await AssertProblemAsync(await PutJsonAsync($"/api/v1/vaults/{vaultId}/executor", new { executorUserId = executor.UserId }), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await GetAsync("/api/v1/owner/executors/eligible"), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/owner/step-up/request"), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await GetAsync("/api/v1/executor/assignments"), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await GetAsync("/api/v1/legal/cases"), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/beneficiary/inheritances/1/receipt"), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await GetAsync($"/api/v1/handover-cases/{caseId}/timeline"), 401, "UNAUTHENTICATED");

        // 403 Forbidden (wrong role)
        await AssertProblemAsync(await GetAsync("/api/v1/executor/assignments", ownerToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await GetAsync("/api/v1/legal/cases", executorToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/owner/step-up/request", null, executorToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await GetAsync("/api/v1/owner/executors/eligible", executorToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await PutJsonAsync($"/api/v1/vaults/{vaultId}/executor", new { executorUserId = executor.UserId }, verifierToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/legal/cases/{caseId}/approve", new { comment = "nope" }, executorToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/legal/cases/{caseId}/documents/{certId}/verify-signature", null, ownerToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/beneficiary/inheritances/1/receipt", new { note = "x" }, executorToken), 403, "FORBIDDEN");

        // EXE-5 Conversation and Timeline are forbidden (403) for disallowed roles
        await AssertProblemAsync(await GetAsync($"/api/v1/handover-cases/{caseId}/conversation/messages", ownerToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/handover-cases/{caseId}/conversation/messages", new { content = "hi" }, benToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await GetAsync($"/api/v1/handover-cases/{caseId}/timeline", benToken), 403, "FORBIDDEN");
    }

    [Fact]
    public async Task Idor_CrossActorAccess_Returns404AndRecordsDeniedAuditLogs()
    {
        var (owner1, owner1Token) = await SeedAndLoginAsync("Owner 1", "owner1", RoleNames.Owner);
        var (_, owner2Token) = await SeedAndLoginAsync("Owner 2", "owner2", RoleNames.Owner);
        var (exec1, exec1Token) = await SeedAndLoginAsync("Exec 1", "exec1", RoleNames.Executor);
        var (exec2, exec2Token) = await SeedAndLoginAsync("Exec 2", "exec2", RoleNames.Executor);
        var (ver1, _) = await SeedAndLoginAsync("Ver 1", "ver1", RoleNames.LegalVerifier);
        var (ver2, ver2Token) = await SeedAndLoginAsync("Ver 2", "ver2", RoleNames.LegalVerifier);
        var (ben1, _) = await SeedAndLoginAsync("Ben 1", "ben1", RoleNames.Beneficiary);
        var (ben2, ben2Token) = await SeedAndLoginAsync("Ben 2", "ben2", RoleNames.Beneficiary);

        // Nominate exec1 deterministically on Active vault
        var vault = await SeedVaultAsync(owner1.UserId, "Owner1 Vault", [(ben1.UserId, 100.00m)]);
        var nomResp = await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = exec1.UserId }, owner1Token);
        Assert.Equal(HttpStatusCode.OK, nomResp.StatusCode);
        var assignmentId = (await JsonAsync(nomResp)).GetProperty("assignmentId").GetInt32();

        // Exec2 cannot accept Exec1's assignment -> 404
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, exec2Token), 404, "NOT_FOUND");
        // Owner2 cannot nominate executor or query eligible executors for Owner1's vault -> 404
        await AssertProblemAsync(await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = exec2.UserId }, owner2Token), 404, "NOT_FOUND");
        await AssertProblemAsync(await GetAsync($"/api/v1/owner/executors/eligible?vaultId={vault.VaultId}", owner2Token), 404, "NOT_FOUND");

        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, exec1Token)).StatusCode);
        var openResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, exec1Token);
        var caseId = (await JsonAsync(openResp)).GetProperty("caseId").GetInt32();

        // Unassigned Exec2 tries to upload death certificate & view detail & send message -> 404 + Denied audit
        await AssertProblemAsync(
            await PostMultipartFileAsync($"/api/v1/executor/cases/{caseId}/death-certificate", CreateSamplePdfBytes(), "cert.pdf", "application/pdf", exec2Token),
            404,
            "NOT_FOUND");
        await AssertProblemAsync(await GetAsync($"/api/v1/executor/cases/{caseId}", exec2Token), 404, "NOT_FOUND");
        await AssertProblemAsync(
            await PostJsonAsync($"/api/v1/handover-cases/{caseId}/conversation/messages", new { content = "sneaky" }, exec2Token),
            404,
            "NOT_FOUND");

        // Owner2 cannot read timeline or halt Owner1's case -> 404
        await AssertProblemAsync(await GetAsync($"/api/v1/handover-cases/{caseId}/timeline", owner2Token), 404, "NOT_FOUND");
        await AssertProblemAsync(
            await PostJsonAsync($"/api/v1/owner/handover-cases/{caseId}/halt", new { reason = "IDOR", otpCode = "123456" }, owner2Token),
            404,
            "NOT_FOUND");

        // Upload & submit so a verifier (ver1 or ver2) is assigned; lock the other verifier out and test IDOR against the unassigned one
        var certResp = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate",
            CreateSamplePdfBytes(),
            "cert.pdf",
            "application/pdf",
            exec1Token);
        var certId = (await JsonAsync(certResp)).GetProperty("documentId").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{caseId}/submit", new { note = "go" }, exec1Token)).StatusCode);

        var assignedVerifierId = await WithDbAsync(db =>
            db.LegalVerifications.Where(v => v.RequestId == caseId).Select(v => v.VerifierId).SingleAsync());
        var unassignedVerifier = assignedVerifierId == ver1.UserId ? ver2 : ver1;
        var unassignedVerifierToken = await LoginTokenAsync(unassignedVerifier.Email);
        var assignedVerifierToken = assignedVerifierId == ver1.UserId ? await LoginTokenAsync(ver1.Email) : ver2Token;

        // Unassigned LegalVerifier gets 404 on detail, verify-signature, approve, conversation -> Denied audit
        await AssertProblemAsync(await GetAsync($"/api/v1/legal/cases/{caseId}", unassignedVerifierToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/legal/cases/{caseId}/documents/{certId}/verify-signature", null, unassignedVerifierToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/legal/cases/{caseId}/approve", new { comment = "idor" }, unassignedVerifierToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/handover-cases/{caseId}/conversation/messages", new { content = "idor" }, unassignedVerifierToken), 404, "NOT_FOUND");

        // Approve cleanly with assigned verifier, Executor releases grants, then test Ben2 IDOR on Ben1's grant
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/legal/cases/{caseId}/approve", new { comment = "ok" }, assignedVerifierToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{caseId}/release", new { note = "release" }, exec1Token)).StatusCode);
        var grantId = await WithDbAsync(db => db.HandoverCases.Where(c => c.RequestId == caseId).Select(c => c.HandoverId).SingleAsync());
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/beneficiary/inheritances/{grantId}/receipt", new { note = "steal" }, ben2Token), 404, "NOT_FOUND");

        // Verify AUDIT_LOGS recorded Denied outcomes for the unauthorized attempts
        await WithDbAsync(async db =>
        {
            var exec2Denied = await db.AuditLogs
                .Where(a => a.UserId == exec2.UserId && a.Result == AuditResults.Denied && a.EntityId == caseId)
                .Select(a => a.Action)
                .ToListAsync();
            Assert.Contains(AuditActions.HandoverDeathCertificateUploaded, exec2Denied);
            Assert.Contains(AuditActions.HandoverMessageSent, exec2Denied);

            var verDenied = await db.AuditLogs
                .Where(a => a.UserId == unassignedVerifier.UserId && a.Result == AuditResults.Denied && a.EntityId == caseId)
                .Select(a => a.Action)
                .ToListAsync();
            Assert.Contains(AuditActions.LegalApproved, verDenied);
            Assert.Contains("Legal.DocumentSignatureVerified", verDenied);
        });
    }

    [Fact]
    public async Task RequestInfo_ThenResubmit_RetainsSameVerifierInRound2_AndApproves()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);
        var (ver1, _) = await SeedAndLoginAsync("Ver1", "ver1", RoleNames.LegalVerifier);
        var (ver2, _) = await SeedAndLoginAsync("Ver2", "ver2", RoleNames.LegalVerifier);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        var (_, _, caseId, _, round1VerifierId) = await SetupPendingLegalCaseAsync(owner, ownerToken, executor, executorToken, ben);
        var round1Email = round1VerifierId == ver1.UserId ? ver1.Email : ver2.Email;
        var round1Token = await LoginTokenAsync(round1Email);

        // Request additional info
        var reqInfoResp = await PostJsonAsync(
            $"/api/v1/legal/cases/{caseId}/request-info",
            new { comment = "Need notarized translation." },
            round1Token);
        Assert.Equal(HttpStatusCode.OK, reqInfoResp.StatusCode);
        var reqInfo = await JsonAsync(reqInfoResp);
        Assert.Equal("Additional_Info", reqInfo.GetProperty("caseStatus").GetString());
        Assert.Equal("Additional_Info", reqInfo.GetProperty("verificationStatus").GetString());

        // Executor uploads AdditionalInformation and resubmits
        var extraResp = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/documents",
            CreateSamplePngBytes(),
            "notarized-translation.png",
            "image/png",
            executorToken,
            new Dictionary<string, string> { ["documentType"] = "AdditionalInformation" });
        Assert.Equal(HttpStatusCode.Created, extraResp.StatusCode);
        var extraDto = await JsonAsync(extraResp);
        Assert.Equal("AdditionalInformation", extraDto.GetProperty("documentType").GetString());
        Assert.Equal(2, extraDto.GetProperty("reviewRound").GetInt32());

        var resubmitResp = await PostJsonAsync(
            $"/api/v1/executor/cases/{caseId}/submit",
            new { note = "Uploaded notarized translation." },
            executorToken);
        Assert.Equal(HttpStatusCode.OK, resubmitResp.StatusCode);
        Assert.Equal("Pending_Legal", (await JsonAsync(resubmitResp)).GetProperty("status").GetString());

        // Verify Round 2 retained the exact same verifier
        await WithDbAsync(async db =>
        {
            var round2 = await db.LegalVerifications.SingleAsync(v => v.RequestId == caseId && v.Round == 2);
            Assert.Equal(round1VerifierId, round2.VerifierId);
            Assert.Equal(VerifierAssignmentMethod.PreviousRoundRetained, round2.AssignmentMethod);
            Assert.Null(round2.CandidatePoolSize);
        });

        // Round 1 verifier approves Round 2 (stops at Approved until Executor releases)
        var approveResp = await PostJsonAsync(
            $"/api/v1/legal/cases/{caseId}/approve",
            new { comment = "Round 2 approved." },
            round1Token);
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);
        var approved = await JsonAsync(approveResp);
        Assert.Equal(2, approved.GetProperty("round").GetInt32());
        Assert.Equal("Approved", approved.GetProperty("caseStatus").GetString());
    }

    [Fact]
    public async Task Reject_ReopensVaultActive_KeepsExecutorActive_AndAllowsOpeningNewCase()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);
        var (_, verifierToken) = await SeedAndLoginAsync("Ver", "ver", RoleNames.LegalVerifier);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        var (vaultId, assignmentId, caseId, _, _) = await SetupPendingLegalCaseAsync(owner, ownerToken, executor, executorToken, ben);

        var rejectResp = await PostJsonAsync(
            $"/api/v1/legal/cases/{caseId}/reject",
            new { comment = "Death certificate unreadable / invalid." },
            verifierToken);
        Assert.Equal(HttpStatusCode.OK, rejectResp.StatusCode);
        var rejected = await JsonAsync(rejectResp);
        Assert.Equal("Rejected", rejected.GetProperty("caseStatus").GetString());
        Assert.Equal("Active", rejected.GetProperty("vaultStatus").GetString());

        await WithDbAsync(async db =>
        {
            var vault = await db.DigitalVaults.SingleAsync(v => v.VaultId == vaultId);
            Assert.Equal(VaultStatus.Active, vault.Status);

            var assign = await db.ExecutorAssignments.SingleAsync(a => a.ExecutorAssignmentId == assignmentId);
            Assert.Equal(ExecutorAssignmentStatus.Active, assign.Status);
        });

        // Executor can open a new case on the same Active vault
        var reopenResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, executorToken);
        Assert.Equal(HttpStatusCode.Created, reopenResp.StatusCode);
        var reopened = await JsonAsync(reopenResp);
        Assert.NotEqual(caseId, reopened.GetProperty("caseId").GetInt32());
        Assert.Equal("Draft", reopened.GetProperty("status").GetString());
    }

    [Fact]
    public async Task OwnerHalt_WithStepUpOtp_CancelsCaseBeforeRelease_IncludingApproved_ResetsVaultAndPol_AndRejectsAfterRelease()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);
        var (verifier, verifierToken) = await SeedAndLoginAsync("Ver", "ver", RoleNames.LegalVerifier);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        // Seed ProofOfLife row via Owner confirm BEFORE opening a handover case (confirming while a handover is open returns 409 HANDOVER_IN_PROGRESS)
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);

        var (vaultId, assignmentId, caseId, _, _) = await SetupPendingLegalCaseAsync(owner, ownerToken, executor, executorToken, ben);

        // Request step-up OTP
        var stepUpResp = await PostJsonAsync("/api/v1/owner/step-up/request", null, ownerToken);
        Assert.Equal(HttpStatusCode.OK, stepUpResp.StatusCode);
        var otp = Mail.LastCodeFor(owner.Email);
        var wrongOtp = otp == "000000" ? "111111" : "000000";

        // Wrong OTP -> 400 INVALID_OTP
        var badHaltResp = await PostJsonAsync(
            $"/api/v1/owner/handover-cases/{caseId}/halt",
            new { reason = "I am alive", otpCode = wrongOtp },
            ownerToken);
        await AssertProblemAsync(badHaltResp, 400, "INVALID_OTP");

        // Valid OTP -> 200 Cancelled, Vault Active, ProofOfLife reset Active
        var haltResp = await PostJsonAsync(
            $"/api/v1/owner/handover-cases/{caseId}/halt",
            new { reason = "I am alive and well", otpCode = otp },
            ownerToken);
        Assert.Equal(HttpStatusCode.OK, haltResp.StatusCode);
        var halted = await JsonAsync(haltResp);
        Assert.Equal("Cancelled", halted.GetProperty("status").GetString());
        Assert.Equal("Active", halted.GetProperty("vaultStatus").GetString());

        await WithDbAsync(async db =>
        {
            var pol = await db.ProofOfLives.SingleAsync(p => p.UserId == owner.UserId);
            Assert.Equal(ProofOfLifeStatus.Active, pol.Status);
            Assert.Equal(0, pol.MissedCount);
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.HandoverHalted && a.EntityId == caseId));
        });

        // Open a second case and approve it (Approved, not released yet): the owner can still halt it
        var open2 = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, executorToken);
        var case2Id = (await JsonAsync(open2)).GetProperty("caseId").GetInt32();
        Assert.Equal(HttpStatusCode.Created, (await PostMultipartFileAsync($"/api/v1/executor/cases/{case2Id}/death-certificate", CreateSamplePdfBytes(), "c2.pdf", "application/pdf", executorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{case2Id}/submit", new { note = "s" }, executorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/legal/cases/{case2Id}/approve", new { comment = "ok" }, verifierToken)).StatusCode);

        Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/step-up/request", null, ownerToken)).StatusCode);
        var otp2 = Mail.LastCodeFor(owner.Email);

        var haltApproved = await PostJsonAsync(
            $"/api/v1/owner/handover-cases/{case2Id}/halt",
            new { reason = "Still alive", otpCode = otp2 },
            ownerToken);
        Assert.Equal(HttpStatusCode.OK, haltApproved.StatusCode);
        var haltedApproved = await JsonAsync(haltApproved);
        Assert.Equal("Cancelled", haltedApproved.GetProperty("status").GetString());
        Assert.Equal("Active", haltedApproved.GetProperty("vaultStatus").GetString());

        // The verifier who approved the halted case is told (case 2 was Approved, so there was no pending review)
        await WithDbAsync(async db => Assert.True(await db.Notifications.AnyAsync(n =>
            n.UserId == verifier.UserId && n.Type == "HandoverHalted" && n.RelatedEntityId == case2Id)));

        // A third case that is approved AND released (In_Progress) can no longer be halted by the owner
        var open3 = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, executorToken);
        var case3Id = (await JsonAsync(open3)).GetProperty("caseId").GetInt32();
        Assert.Equal(HttpStatusCode.Created, (await PostMultipartFileAsync($"/api/v1/executor/cases/{case3Id}/death-certificate", CreateSamplePdfBytes(), "c3.pdf", "application/pdf", executorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{case3Id}/submit", new { note = "s" }, executorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/legal/cases/{case3Id}/approve", new { comment = "ok" }, verifierToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{case3Id}/release", new { note = "go" }, executorToken)).StatusCode);

        Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/step-up/request", null, ownerToken)).StatusCode);
        var otp3 = Mail.LastCodeFor(owner.Email);
        var haltReleased = await PostJsonAsync(
            $"/api/v1/owner/handover-cases/{case3Id}/halt",
            new { reason = "Too late", otpCode = otp3 },
            ownerToken);
        await AssertProblemAsync(haltReleased, 409, "HANDOVER_INVALID_STATE");
        _ = vaultId;
    }

    [Fact]
    public async Task AssignmentTimeoutDoesNotRandomize_ButCaseDeclineAndTimeoutDoReplaceTheExecutor()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (exec1, _) = await SeedAndLoginAsync("Exec 1", "exec1", RoleNames.Executor);
        var (exec2, _) = await SeedAndLoginAsync("Exec 2", "exec2", RoleNames.Executor);
        var (exec3, _) = await SeedAndLoginAsync("Exec 3", "exec3", RoleNames.Executor);
        var (exec4, _) = await SeedAndLoginAsync("Exec 4", "exec4", RoleNames.Executor);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        var vault = await SeedVaultAsync(owner.UserId, "Timeout Vault", [(ben.UserId, 100.00m)]);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);

        // Nominate exec1 -> Pending assignment
        var nomResp = await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = exec1.UserId }, ownerToken);
        Assert.Equal(HttpStatusCode.OK, nomResp.StatusCode);
        var nominated = await JsonAsync(nomResp);
        var firstAssignId = nominated.GetProperty("assignmentId").GetInt32();
        var firstExecId = nominated.GetProperty("executorId").GetInt32();

        // Advance clock past 7-day accept SLA -> the assignment expires, NO replacement is picked, the owner is told
        Time.Advance(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(5));
        using (var scope = Factory.Services.CreateScope())
        {
            var executorService = scope.ServiceProvider.GetRequiredService<IExecutorService>();
            var expiredCount = await executorService.ProcessExpiredAssignmentsAsync();
            Assert.Equal(1, expiredCount);
        }

        await WithDbAsync(async db =>
        {
            var expired = await db.ExecutorAssignments.SingleAsync(a => a.ExecutorAssignmentId == firstAssignId);
            Assert.Equal(ExecutorAssignmentStatus.Declined, expired.Status);
            Assert.Equal("Accept SLA expired", expired.EndReason);
            Assert.Single(await db.ExecutorAssignments.Where(a => a.VaultId == vault.VaultId).ToListAsync());
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == owner.UserId && n.Type == "ExecutorAcceptExpired"));
        });

        // Advance past ProofOfLife (90 + 30 days) -> trigger DeadManSwitch case; only now the system picks a random verified professional
        Time.Advance(TimeSpan.FromDays(121));
        using (var scope = Factory.Services.CreateScope())
        {
            var polService = scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>();
            var triggered = await polService.ProcessDueAsync();
            Assert.Equal(1, triggered);
        }

        var secondAssign = await WithDbAsync(async db =>
        {
            var open = await db.ExecutorAssignments.SingleAsync(a =>
                a.VaultId == vault.VaultId && a.Status == ExecutorAssignmentStatus.Pending);
            Assert.NotEqual(firstExecId, open.ExecutorId);
            Assert.Equal(ExecutorAssignmentMethod.SystemRandom, open.AssignmentMethod);
            Assert.Equal(3, open.CandidatePoolSize);
            return open;
        });
        var secondUser = new[] { exec1, exec2, exec3, exec4 }.Single(u => u.UserId == secondAssign.ExecutorId);
        var secondToken = await LoginTokenAsync(secondUser.Email);

        var caseId = await WithDbAsync(db =>
            db.HandoverRequests.Where(r => r.VaultId == vault.VaultId).Select(r => r.RequestId).SingleAsync());

        // The random executor declines the Pending_Executor case -> system randomly assigns another eligible executor
        var declineCaseResp = await PostJsonAsync(
            $"/api/v1/executor/cases/{caseId}/decline",
            new { reason = "Conflict of interest" },
            secondToken);
        Assert.Equal(HttpStatusCode.OK, declineCaseResp.StatusCode);
        var declinedDto = await JsonAsync(declineCaseResp);
        Assert.Equal("Pending_Executor", declinedDto.GetProperty("status").GetString());
        var thirdExecId = declinedDto.GetProperty("executorId").GetInt32();
        Assert.NotEqual(firstExecId, thirdExecId);
        Assert.NotEqual(secondAssign.ExecutorId, thirdExecId);

        // Advance clock past 7-day case accept SLA -> ProcessExpiredCaseAcceptancesAsync assigns the 4th eligible executor
        Time.Advance(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(5));
        using (var scope = Factory.Services.CreateScope())
        {
            var handoverService = scope.ServiceProvider.GetRequiredService<IHandoverService>();
            var expiredCases = await handoverService.ProcessExpiredCaseAcceptancesAsync();
            Assert.Equal(1, expiredCases);
        }

        await WithDbAsync(async db =>
        {
            var req = await db.HandoverRequests.SingleAsync(r => r.RequestId == caseId);
            Assert.Equal(HandoverRequestStatus.Pending_Executor, req.Status);
            Assert.NotNull(req.ExecutorId);
            Assert.NotEqual(firstExecId, req.ExecutorId);
            Assert.NotEqual(secondAssign.ExecutorId, req.ExecutorId);
            Assert.NotEqual(thirdExecId, req.ExecutorId);

            var assignments = await db.ExecutorAssignments.Where(a => a.VaultId == vault.VaultId).ToListAsync();
            Assert.Equal(4, assignments.Count);
            Assert.Equal(3, assignments.Count(a => a.Status == ExecutorAssignmentStatus.Declined));
            Assert.Single(assignments, a => a.ExecutorId == req.ExecutorId && a.Status == ExecutorAssignmentStatus.Pending);
        });
    }

    [Fact]
    public async Task FileUploadValidation_InvalidMagicBytesReturns415_AndOversizeReturns413()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        var vault = await SeedVaultAsync(owner.UserId, "Upload Vault", [(ben.UserId, 100.00m)]);
        var nomResp = await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = executor.UserId }, ownerToken);
        var assignmentId = (await JsonAsync(nomResp)).GetProperty("assignmentId").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, executorToken)).StatusCode);
        var openResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, executorToken);
        var caseId = (await JsonAsync(openResp)).GetProperty("caseId").GetInt32();

        // Spoofed PDF (invalid magic bytes) -> 415 UNSUPPORTED_MEDIA_TYPE
        var spoofedBytes = "MZ-not-a-real-pdf-file"u8.ToArray();
        var badMagicResp = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate",
            spoofedBytes,
            "spoofed.pdf",
            "application/pdf",
            executorToken);
        await AssertProblemAsync(badMagicResp, 415, FileValidationRules.UnsupportedMediaTypeCode);

        // Oversize PDF (10 MB + 1 byte, within Kestrel 11 MB request limit) -> 413 FILE_TOO_LARGE
        var oversize = new byte[10 * 1024 * 1024 + 1];
        "%PDF-1.7\n"u8.CopyTo(oversize);
        var oversizeResp = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate",
            oversize,
            "oversize.pdf",
            "application/pdf",
            executorToken);
        await AssertProblemAsync(oversizeResp, 413, FileValidationRules.FileTooLargeCode);

        Assert.Equal(0, await WithDbAsync(db => db.HandoverDocuments.CountAsync(d => d.RequestId == caseId)));
    }

    [Fact]
    public async Task ParallelApproveAndReject_OnlyOneSucceeds_AndLoserReceives409()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);
        var (_, verifierToken) = await SeedAndLoginAsync("Ver", "ver", RoleNames.LegalVerifier);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        var (_, _, caseId, _, _) = await SetupPendingLegalCaseAsync(owner, ownerToken, executor, executorToken, ben);

        var detailResp = await GetAsync($"/api/v1/legal/cases/{caseId}", verifierToken);
        Assert.Equal(HttpStatusCode.OK, detailResp.StatusCode);
        var version = (await JsonAsync(detailResp)).GetProperty("version").GetString()!;

        // Fire Approve and Reject concurrently with the same ConcurrencyStamp version
        var approveTask = PostJsonAsync(
            $"/api/v1/legal/cases/{caseId}/approve",
            new { comment = "Parallel approve", version },
            verifierToken);
        var rejectTask = PostJsonAsync(
            $"/api/v1/legal/cases/{caseId}/reject",
            new { comment = "Parallel reject", version },
            verifierToken);

        var responses = await Task.WhenAll(approveTask, rejectTask);

        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        var loser = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("application/problem+json", loser.Content.Headers.ContentType?.MediaType);
        var loserCode = (await JsonAsync(loser)).GetProperty("code").GetString();
        Assert.Contains(loserCode, new[] { "CONCURRENCY_CONFLICT", "HANDOVER_INVALID_STATE" });

        // Verify database consistency: only 1 decision persisted
        await WithDbAsync(async db =>
        {
            var lv = await db.LegalVerifications.SingleAsync(v => v.RequestId == caseId);
            Assert.Contains(lv.Status, new[] { LegalVerificationStatus.Approved, LegalVerificationStatus.Rejected });

            var sigCount = await db.DigitalSignatures.CountAsync(s => s.VerificationId == lv.VerificationId);
            Assert.Equal(lv.Status == LegalVerificationStatus.Approved ? 1 : 0, sigCount);
        });
    }

    [Fact]
    public async Task Owner_GetEligibleExecutors_FiltersByVaultSearchAndPaging_WithoutLeakingPii()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner, RoleNames.Executor);
        var (exec1, _) = await SeedAndLoginAsync("Alice Tran", "exec1", RoleNames.Executor);
        var (exec2, _) = await SeedAndLoginAsync("Bob Nguyen", "exec2", RoleNames.Executor, RoleNames.Beneficiary);
        var (exec3, _) = await SeedAndLoginAsync("Alice Le", "exec3", RoleNames.Executor);

        var vault = await SeedVaultAsync(owner.UserId, "Eligibility Vault", [(exec2.UserId, 100.00m)]);

        // Unfiltered with vaultId: excludes owner (even with Executor role) and exec2 (active beneficiary)
        var allResp = await GetAsync($"/api/v1/owner/executors/eligible?vaultId={vault.VaultId}&page=1&pageSize=10", ownerToken);
        Assert.Equal(HttpStatusCode.OK, allResp.StatusCode);
        var allJson = await JsonAsync(allResp);
        Assert.Equal(2, allJson.GetProperty("totalCount").GetInt32());
        var ids = allJson.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("userId").GetInt32()).ToList();
        Assert.Contains(exec1.UserId, ids);
        Assert.Contains(exec3.UserId, ids);
        Assert.DoesNotContain(owner.UserId, ids);
        Assert.DoesNotContain(exec2.UserId, ids);

        foreach (var item in allJson.GetProperty("items").EnumerateArray())
        {
            Assert.False(item.TryGetProperty("email", out _));
            Assert.False(item.TryGetProperty("phone", out _));
        }

        // Case-insensitive search + paging
        var searchResp = await GetAsync($"/api/v1/owner/executors/eligible?vaultId={vault.VaultId}&search=ALICE&page=1&pageSize=1", ownerToken);
        Assert.Equal(HttpStatusCode.OK, searchResp.StatusCode);
        var searchJson = await JsonAsync(searchResp);
        Assert.Equal(2, searchJson.GetProperty("totalCount").GetInt32());
        Assert.Single(searchJson.GetProperty("items").EnumerateArray());
        Assert.Equal("Alice Le", searchJson.GetProperty("items")[0].GetProperty("fullName").GetString());
    }

    [Fact]
    public async Task ClosedVault_BlocksExecutorNominationAcceptanceAndCaseOpen_WithVaultClosed()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (exec1, exec1Token) = await SeedAndLoginAsync("Exec 1", "exec1", RoleNames.Executor);
        var (exec2, _) = await SeedAndLoginAsync("Exec 2", "exec2", RoleNames.Executor);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        var vault = await SeedVaultAsync(owner.UserId, "Closeable Vault", [(ben.UserId, 100.00m)]);
        var nomResp = await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = exec1.UserId }, ownerToken);
        Assert.Equal(HttpStatusCode.OK, nomResp.StatusCode);
        var assignmentId = (await JsonAsync(nomResp)).GetProperty("assignmentId").GetInt32();

        // Owner soft-deletes (closes) the vault -> open executor assignment is also revoked
        var deleteResp = await DeleteAsync($"/api/v1/vaults/{vault.VaultId}", ownerToken);
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        await WithDbAsync(async db =>
        {
            var closedAssignment = await db.ExecutorAssignments.SingleAsync(a => a.ExecutorAssignmentId == assignmentId);
            Assert.Equal(ExecutorAssignmentStatus.Revoked, closedAssignment.Status);
            Assert.NotNull(closedAssignment.EndedAt);
        });

        // Executor cannot accept assignment & Owner cannot nominate another executor
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, exec1Token), 409, "VAULT_CLOSED");
        await AssertProblemAsync(await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = exec2.UserId }, ownerToken), 409, "VAULT_CLOSED");
    }

    [Fact]
    public async Task ProofOfLifeOverdue_OnActiveVaultWithoutExecutor_RandomlySelectsEligibleExecutor()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (executor, _) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        var vault = await SeedVaultAsync(owner.UserId, "No-Executor Vault", [(ben.UserId, 100.00m)]);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);

        Time.Advance(TimeSpan.FromDays(121));
        using (var scope = Factory.Services.CreateScope())
        {
            var polService = scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>();
            var triggered = await polService.ProcessDueAsync();
            Assert.Equal(1, triggered);
        }

        await WithDbAsync(async db =>
        {
            var req = await db.HandoverRequests.SingleAsync(r => r.VaultId == vault.VaultId);
            Assert.Equal(HandoverRequestStatus.Pending_Executor, req.Status);
            Assert.Equal(executor.UserId, req.ExecutorId);

            var assignment = await db.ExecutorAssignments.SingleAsync(a => a.VaultId == vault.VaultId);
            Assert.Equal(ExecutorAssignmentMethod.SystemRandom, assignment.AssignmentMethod);
            Assert.Equal(1, assignment.CandidatePoolSize);
            Assert.Equal(executor.UserId, assignment.ExecutorId);
        });
    }
}
