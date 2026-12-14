using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>
/// Edge cases for the evidence requirement, the owner halt window (Approved only, not after release) and the
/// proof-of-life row created together with the first vault.
/// </summary>
public sealed class EvidenceHaltAndProofOfLifeEdgeIntegrationTests : HandoverIntegrationTestBase
{
    private sealed record Setup(User Owner, string OwnerToken, User Executor, string ExecutorToken, string VerifierToken, int VaultId, int AssignmentId);

    private async Task<Setup> NewSetupAsync()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);
        var (_, verifierToken) = await SeedAndLoginAsync("Ver", "ver", RoleNames.LegalVerifier);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);
        var vault = await SeedVaultAsync(owner.UserId, "Vault", [(ben.UserId, 100m)]);
        var nominated = await JsonAsync(await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = executor.UserId }, ownerToken));
        var assignmentId = nominated.GetProperty("assignmentId").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, executorToken)).StatusCode);
        return new Setup(owner, ownerToken, executor, executorToken, verifierToken, vault.VaultId, assignmentId);
    }

    private async Task<int> OpenCaseAsync(Setup s)
    {
        var open = await PostJsonAsync($"/api/v1/executor/assignments/{s.AssignmentId}/handover-cases", null, s.ExecutorToken);
        Assert.Equal(HttpStatusCode.Created, open.StatusCode);
        return (await JsonAsync(open)).GetProperty("caseId").GetInt32();
    }

    private async Task UploadCertAndSubmitAsync(Setup s, int caseId)
    {
        Assert.Equal(HttpStatusCode.Created, (await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate", CreateSamplePdfBytes(), "c.pdf", "application/pdf", s.ExecutorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{caseId}/submit", new { note = "s" }, s.ExecutorToken)).StatusCode);
    }

    private async Task<int> ApprovedCaseAsync(Setup s)
    {
        var caseId = await OpenCaseAsync(s);
        await UploadCertAndSubmitAsync(s, caseId);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/legal/cases/{caseId}/approve", new { comment = "ok" }, s.VerifierToken)).StatusCode);
        return caseId;
    }

    private async Task<string> StepUpOtpAsync(Setup s)
    {
        Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/step-up/request", null, s.OwnerToken)).StatusCode);
        return Mail.LastCodeFor(s.Owner.Email);
    }

    private Task<HandoverRequestStatus> StatusAsync(int caseId)
        => WithDbAsync(async db => (await db.HandoverRequests.SingleAsync(r => r.RequestId == caseId)).Status);

    // ---------------------------------------------------------------- evidence

    [Fact]
    public async Task Submit_CountsOnlyActiveEvidence_SupersededAndCompletionReportDocumentsDoNotCount_StateUnchanged()
    {
        var s = await NewSetupAsync();
        var caseId = await OpenCaseAsync(s);
        Assert.Equal(HttpStatusCode.Created, (await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate", CreateSamplePdfBytes(), "c.pdf", "application/pdf", s.ExecutorToken)).StatusCode);
        await WithDbAsync(async db =>
        {
            foreach (var d in await db.HandoverDocuments.Where(d => d.RequestId == caseId).ToListAsync())
            {
                d.Status = HandoverDocumentStatus.Superseded;
            }

            db.HandoverDocuments.Add(new HandoverDocument
            {
                RequestId = caseId,
                DocumentType = HandoverDocumentType.CompletionReport,
                Status = HandoverDocumentStatus.Active,
                FileName = "r.pdf",
                FileType = "application/pdf",
                StoragePath = "x",
                Sha256 = new string('a', 64),
                SizeBytes = 10,
                ReviewRound = 1,
                UploadedBy = s.Executor.UserId,
            });
            await db.SaveChangesAsync();
        });
        var auditsBefore = await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == AuditActions.HandoverSubmitted));

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/executor/cases/{caseId}/submit", new { note = "n" }, s.ExecutorToken), 422, "EVIDENCE_REQUIRED");

        Assert.Equal(HandoverRequestStatus.Draft, await StatusAsync(caseId));
        await WithDbAsync(async db =>
        {
            Assert.Empty(await db.LegalVerifications.Where(v => v.RequestId == caseId).ToListAsync()); // no verifier assigned = no partial write
            Assert.Equal(auditsBefore, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.HandoverSubmitted));
        });
    }

    [Fact]
    public async Task LegalApprove_WithoutActiveEvidence_Returns422_StaysPendingLegal_NoSignature()
    {
        var s = await NewSetupAsync();
        var caseId = await OpenCaseAsync(s);
        await UploadCertAndSubmitAsync(s, caseId);
        await WithDbAsync(async db =>
        {
            foreach (var d in await db.HandoverDocuments.Where(d => d.RequestId == caseId).ToListAsync())
            {
                d.Status = HandoverDocumentStatus.Superseded;
            }

            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/legal/cases/{caseId}/approve", new { comment = "ok" }, s.VerifierToken), 422, "EVIDENCE_REQUIRED");

        Assert.Equal(HandoverRequestStatus.Pending_Legal, await StatusAsync(caseId));
        await WithDbAsync(async db =>
        {
            Assert.Equal(LegalVerificationStatus.Pending, (await db.LegalVerifications.SingleAsync(v => v.RequestId == caseId)).Status);
            Assert.False(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.LegalApproved && a.EntityId == caseId));
            Assert.Equal(VaultStatus.UnderHandover, (await db.DigitalVaults.SingleAsync(v => v.VaultId == s.VaultId)).Status);
        });
    }

    [Fact]
    public async Task ResubmitAfterAdditionalInfo_WithNoActiveEvidenceLeft_Returns422_StaysAdditionalInfo()
    {
        var s = await NewSetupAsync();
        var caseId = await OpenCaseAsync(s);
        await UploadCertAndSubmitAsync(s, caseId);
        var verifierId = await WithDbAsync(db => db.LegalVerifications.Where(v => v.RequestId == caseId).Select(v => v.VerifierId).SingleAsync());
        var verifierEmail = await WithDbAsync(db => db.Users.Where(u => u.UserId == verifierId).Select(u => u.Email).SingleAsync());
        var verifierToken = await LoginTokenAsync(verifierEmail);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/legal/cases/{caseId}/request-info", new { comment = "more" }, verifierToken)).StatusCode);
        await WithDbAsync(async db =>
        {
            foreach (var d in await db.HandoverDocuments.Where(d => d.RequestId == caseId).ToListAsync())
            {
                d.Status = HandoverDocumentStatus.Superseded;
            }

            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/executor/cases/{caseId}/submit", new { note = "again" }, s.ExecutorToken), 422, "EVIDENCE_REQUIRED");
        Assert.Equal(HandoverRequestStatus.Additional_Info, await StatusAsync(caseId));

        // uploading one more document fixes it
        Assert.Equal(HttpStatusCode.Created, (await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/documents", CreateSamplePngBytes(), "n.png", "image/png", s.ExecutorToken,
            new Dictionary<string, string> { ["documentType"] = "AdditionalInformation" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{caseId}/submit", new { note = "again" }, s.ExecutorToken)).StatusCode);
        Assert.Equal(HandoverRequestStatus.Pending_Legal, await StatusAsync(caseId));
    }

    // ---------------------------------------------------------------- halt

    [Fact]
    public async Task Halt_AtApproved_WithWrongOtp_Returns400_CaseStaysApproved_AndTheRightOtpStillWorks()
    {
        var s = await NewSetupAsync();
        var caseId = await ApprovedCaseAsync(s);
        var otp = await StepUpOtpAsync(s);
        var wrong = otp == "000000" ? "111111" : "000000";

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/owner/handover-cases/{caseId}/halt", new { reason = "alive", otpCode = wrong }, s.OwnerToken), 400, "INVALID_OTP");
        Assert.Equal(HandoverRequestStatus.Approved, await StatusAsync(caseId));
        Assert.Equal(VaultStatus.UnderHandover, await WithDbAsync(async db => (await db.DigitalVaults.SingleAsync(v => v.VaultId == s.VaultId)).Status));

        var ok = await PostJsonAsync($"/api/v1/owner/handover-cases/{caseId}/halt", new { reason = "alive", otpCode = otp }, s.OwnerToken);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HandoverRequestStatus.Cancelled, await StatusAsync(caseId));
    }

    [Fact]
    public async Task Halt_IsRefusedFromInProgressOnwards_AndOtherOwnersCannotHaltTheCase()
    {
        var s = await NewSetupAsync();
        var (_, strangerToken) = await SeedAndLoginAsync("Stranger", "stranger", RoleNames.Owner);
        var caseId = await ApprovedCaseAsync(s);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{caseId}/release", new { note = "go" }, s.ExecutorToken)).StatusCode);

        // In_Progress and (after completing) Completed: 409, no change
        var otp = await StepUpOtpAsync(s);
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/owner/handover-cases/{caseId}/halt", new { reason = "x", otpCode = otp }, s.OwnerToken), 409, "HANDOVER_INVALID_STATE");
        Assert.Equal(HandoverRequestStatus.In_Progress, await StatusAsync(caseId));
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{caseId}/complete", new { note = "done" }, s.ExecutorToken)).StatusCode);
        otp = await StepUpOtpAsync(s);
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/owner/handover-cases/{caseId}/halt", new { reason = "x", otpCode = otp }, s.OwnerToken), 409, "HANDOVER_INVALID_STATE");
        Assert.Equal(HandoverRequestStatus.Completed, await StatusAsync(caseId));

        // someone else's case: 404 (checked on a fresh Approved case is not possible, the vault is closed) -> unknown id is also 404
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/owner/handover-cases/{caseId}/halt", new { reason = "x", otpCode = "123456" }, strangerToken), 404, "NOT_FOUND");
    }

    [Fact]
    public async Task HaltAndReleaseRaceAtApproved_ExactlyOneWins_StateIsConsistent_NeverA500()
    {
        var s = await NewSetupAsync();
        var caseId = await ApprovedCaseAsync(s);
        var otp = await StepUpOtpAsync(s);

        var halt = PostJsonAsync($"/api/v1/owner/handover-cases/{caseId}/halt", new { reason = "alive", otpCode = otp }, s.OwnerToken);
        var release = PostJsonAsync($"/api/v1/executor/cases/{caseId}/release", new { note = "go" }, s.ExecutorToken);
        await Task.WhenAll(halt, release);

        Assert.True((int)(await halt).StatusCode < 500, $"halt {(int)(await halt).StatusCode}");
        Assert.True((int)(await release).StatusCode < 500, $"release {(int)(await release).StatusCode}");
        Assert.False((await halt).StatusCode == HttpStatusCode.OK && (await release).StatusCode == HttpStatusCode.OK, "halt and release must not both succeed");
        var (status, vault) = await WithDbAsync(async db => (
            (await db.HandoverRequests.SingleAsync(r => r.RequestId == caseId)).Status,
            (await db.DigitalVaults.SingleAsync(v => v.VaultId == s.VaultId)).Status));
        if (status == HandoverRequestStatus.Cancelled)
        {
            Assert.Equal(VaultStatus.Active, vault);
            Assert.Equal(HttpStatusCode.OK, (await halt).StatusCode);
        }
        else
        {
            Assert.Equal(HandoverRequestStatus.In_Progress, status);
            Assert.Equal(VaultStatus.Released, vault);
            Assert.Equal(HttpStatusCode.OK, (await release).StatusCode);
        }
    }

    // ---------------------------------------------------------------- proof of life row with the vault

    [Fact]
    public async Task ConcurrentVaultCreation_ByTheSameOwner_NeverA500_AndExactlyOneProofOfLifeRow()
    {
        var (owner, token) = await SeedAndLoginAsync("Owner", "race", RoleNames.Owner);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            PostJsonAsync("/api/v1/vaults", new { name = $"V{i}" }, token)));

        Assert.All(results, r => Assert.True((int)r.StatusCode < 500, $"vault create returned {(int)r.StatusCode}"));
        var created = results.Count(r => r.StatusCode == HttpStatusCode.Created);
        Assert.True(created >= 1);
        await WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.ProofOfLives.CountAsync(p => p.UserId == owner.UserId));
            Assert.Equal(created, await db.DigitalVaults.CountAsync(v => v.OwnerId == owner.UserId));
        });
    }

    [Fact]
    public async Task ProofOfLifeFromVaultCreation_WithAPendingInvitation_DoesNotOpenACaseBeforeItIsDue()
    {
        var (owner, token) = await SeedAndLoginAsync("Owner", "pol", RoleNames.Owner);
        var vaultId = (await JsonAsync(await PostJsonAsync("/api/v1/vaults", new { name = "V" }, token))).GetProperty("id").GetInt32();
        var invite = await PostJsonAsync($"/api/v1/vaults/{vaultId}/executor-invitations", new { email = NewEmail("inv") }, token);
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);

        // 119 days after creation: still inside frequency (90) + grace (30) -> nothing happens
        Time.Advance(TimeSpan.FromDays(119));
        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DigitalVault.BLL.Interfaces.IProofOfLifeMonitorService>().ProcessDueAsync();
        }

        await WithDbAsync(async db =>
        {
            Assert.Empty(await db.HandoverRequests.Where(r => r.VaultId == vaultId).ToListAsync());
            Assert.Equal(InvitationStatus.Pending, (await db.Invitations.SingleAsync(i => i.VaultId == vaultId)).Status);
        });
        _ = owner;
    }
}
