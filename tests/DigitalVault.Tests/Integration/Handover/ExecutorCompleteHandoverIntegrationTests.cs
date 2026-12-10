using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>
/// The Executor closes a released handover manually (<c>POST /executor/cases/{id}/complete</c>);
/// receipts by beneficiaries never close the vault on their own.
/// </summary>
public sealed class ExecutorCompleteHandoverIntegrationTests : HandoverIntegrationTestBase
{
    private sealed record Arrangement(
        User Owner, string OwnerToken,
        User Executor, string ExecutorToken,
        User Ben1, string Ben1Token,
        User Ben2, string Ben2Token,
        Vault Vault, int RequestId, int AssignmentId, Dictionary<int, int> GrantByBeneficiary);

    private async Task<Arrangement> ArrangeAsync(HandoverRequestStatus requestStatus = HandoverRequestStatus.In_Progress)
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Nguyen Van An", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Le Hoang Cuong", "executor", RoleNames.Executor);
        var (ben1, ben1Token) = await SeedAndLoginAsync("Hoang Gia Huy", "ben1", RoleNames.Beneficiary);
        var (ben2, ben2Token) = await SeedAndLoginAsync("Bui Thanh Thao", "ben2", RoleNames.Beneficiary);
        var released = requestStatus == HandoverRequestStatus.In_Progress;
        var vault = await SeedVaultAsync(owner.UserId, "An Primary Vault", [(ben1.UserId, 60m), (ben2.UserId, 40m)],
            released ? VaultStatus.Released : VaultStatus.UnderHandover);

        var (requestId, assignmentId, grants) = await WithDbAsync(async db =>
        {
            var now = Time.GetUtcNow().UtcDateTime;
            var assignment = new ExecutorAssignment
            {
                VaultId = vault.VaultId,
                ExecutorId = executor.UserId,
                Status = ExecutorAssignmentStatus.Active,
                AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
                AssignedAt = now,
            };
            var request = new HandoverRequest
            {
                VaultId = vault.VaultId,
                ExecutorId = executor.UserId,
                CaseNumber = $"HC-{Guid.NewGuid():N}"[..20],
                RequestType = HandoverRequestType.ExecutorReport,
                Status = requestStatus,
                InitiatedAt = now,
            };
            db.ExecutorAssignments.Add(assignment);
            db.HandoverRequests.Add(request);
            await db.SaveChangesAsync();

            var map = new Dictionary<int, int>();
            if (released)
            {
                var allocations = await db.BeneficiaryAssignments
                    .Where(b => b.Asset.VaultId == vault.VaultId).ToListAsync();
                foreach (var allocation in allocations)
                {
                    var grant = new HandoverCase
                    {
                        RequestId = request.RequestId,
                        AssignmentId = allocation.AssignmentId,
                        Status = HandoverCaseStatus.In_Progress,
                        GrantedAt = now,
                    };
                    db.HandoverCases.Add(grant);
                    await db.SaveChangesAsync();
                    map[allocation.BeneficiaryId] = grant.HandoverId;
                }
            }

            return (request.RequestId, assignment.ExecutorAssignmentId, map);
        });

        return new Arrangement(owner, ownerToken, executor, executorToken, ben1, ben1Token, ben2, ben2Token,
            vault, requestId, assignmentId, grants);
    }

    private async Task StepUpAsync(User user, string token)
    {
        var request = await PostJsonAsync("/api/v1/beneficiary/step-up/request", null, token);
        Assert.Equal(HttpStatusCode.OK, request.StatusCode);
        var challengeId = (await JsonAsync(request)).GetProperty("challengeId").GetInt32();
        var verify = await PostJsonAsync("/api/v1/beneficiary/step-up/verify",
            new { challengeId, code = Mail.LastCodeFor(user.Email) }, token);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
    }

    [Fact]
    public async Task Given_AllReceiptsConfirmed_When_LastBeneficiaryConfirms_Then_VaultStaysReleased_AndExecutorCompletesManually()
    {
        var a = await ArrangeAsync();

        var r1 = await PostJsonAsync($"/api/v1/beneficiary/inheritances/{a.GrantByBeneficiary[a.Ben1.UserId]}/receipt", new { note = "ok" }, a.Ben1Token);
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        var r2 = await PostJsonAsync($"/api/v1/beneficiary/inheritances/{a.GrantByBeneficiary[a.Ben2.UserId]}/receipt", new { note = "ok" }, a.Ben2Token);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        var receipt2 = await JsonAsync(r2);
        Assert.Equal("In_Progress", receipt2.GetProperty("requestStatus").GetString());
        Assert.False(receipt2.GetProperty("requestAutoCompleted").GetBoolean());

        await WithDbAsync(async db =>
        {
            Assert.Equal(VaultStatus.Released, (await db.DigitalVaults.SingleAsync(v => v.VaultId == a.Vault.VaultId)).Status);
            Assert.Equal(HandoverRequestStatus.In_Progress, (await db.HandoverRequests.SingleAsync(r => r.RequestId == a.RequestId)).Status);
            Assert.Equal(ExecutorAssignmentStatus.Active, (await db.ExecutorAssignments.SingleAsync(x => x.ExecutorAssignmentId == a.AssignmentId)).Status);
            Assert.Contains(await db.Notifications.Where(n => n.UserId == a.Executor.UserId).Select(n => n.Type).ToListAsync(),
                t => t == "AllReceiptsConfirmed");
        });

        var complete = await PostJsonAsync($"/api/v1/executor/cases/{a.RequestId}/complete", new { note = "All done." }, a.ExecutorToken);
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        Assert.Equal("Completed", (await JsonAsync(complete)).GetProperty("status").GetString());

        await WithDbAsync(async db =>
        {
            Assert.Equal(VaultStatus.Closed, (await db.DigitalVaults.SingleAsync(v => v.VaultId == a.Vault.VaultId)).Status);
            var req = await db.HandoverRequests.SingleAsync(r => r.RequestId == a.RequestId);
            Assert.Equal(HandoverRequestStatus.Completed, req.Status);
            Assert.NotNull(req.CompletedAt);
            var assignment = await db.ExecutorAssignments.SingleAsync(x => x.ExecutorAssignmentId == a.AssignmentId);
            Assert.Equal(ExecutorAssignmentStatus.Completed, assignment.Status);
            Assert.NotNull(assignment.EndedAt);
            var history = await db.HandoverStatusHistories.SingleAsync(h => h.RequestId == a.RequestId && h.Action == "CompleteHandover");
            Assert.Equal(RoleNames.Executor, history.ActorRole);
            Assert.Equal(a.Executor.UserId, history.ActorUserId);
            Assert.Equal("All done.", history.Reason);
            var actions = await db.AuditLogs.Select(l => l.Action).ToListAsync();
            Assert.Contains(AuditActions.HandoverCompleted, actions);
            Assert.Contains(AuditActions.VaultClosed, actions);
        });
    }

    [Fact]
    public async Task Given_PartialReceipts_When_ExecutorCompletes_Then_ClosedAndBeneficiariesStillReadAndConfirm()
    {
        var a = await ArrangeAsync();
        var grant1 = a.GrantByBeneficiary[a.Ben1.UserId];
        var grant2 = a.GrantByBeneficiary[a.Ben2.UserId];

        Assert.Equal(HttpStatusCode.OK,
            (await PostJsonAsync($"/api/v1/beneficiary/inheritances/{grant1}/receipt", new { note = "ok" }, a.Ben1Token)).StatusCode);

        var complete = await PostJsonAsync($"/api/v1/executor/cases/{a.RequestId}/complete", null, a.ExecutorToken);
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);

        await WithDbAsync(async db =>
        {
            Assert.Equal(VaultStatus.Closed, (await db.DigitalVaults.SingleAsync(v => v.VaultId == a.Vault.VaultId)).Status);
            var history = await db.HandoverStatusHistories.SingleAsync(h => h.RequestId == a.RequestId && h.Action == "CompleteHandover");
            Assert.Equal("Handover completed by executor.", history.Reason);
            Assert.Equal(HandoverCaseStatus.In_Progress, (await db.HandoverCases.SingleAsync(c => c.HandoverId == grant2)).Status);
        });

        // Beneficiary with a still-unreceived grant keeps access after the vault is Closed.
        await StepUpAsync(a.Ben2, a.Ben2Token);
        var detail = await GetAsync($"/api/v1/beneficiary/inheritances/{grant2}", a.Ben2Token);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal("top-secret", (await JsonAsync(detail)).GetProperty("secret").GetProperty("seed").GetString());

        // ...and can still confirm receipt; this must not try to complete again.
        var late = await PostJsonAsync($"/api/v1/beneficiary/inheritances/{grant2}/receipt", new { note = "late" }, a.Ben2Token);
        Assert.Equal(HttpStatusCode.OK, late.StatusCode);
        var lateBody = await JsonAsync(late);
        Assert.Equal("Received", lateBody.GetProperty("grantStatus").GetString());
        Assert.Equal("Completed", lateBody.GetProperty("requestStatus").GetString());
        await WithDbAsync(async db =>
            Assert.Single(await db.HandoverStatusHistories.Where(h => h.RequestId == a.RequestId && h.Action == "CompleteHandover").ToListAsync()));
    }

    [Fact]
    public async Task Given_ReleasedCase_When_CompleteCalledTwice_Then_SecondIsInvalidStateConflict()
    {
        var a = await ArrangeAsync();

        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{a.RequestId}/complete", null, a.ExecutorToken)).StatusCode);
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/executor/cases/{a.RequestId}/complete", null, a.ExecutorToken), 409, "HANDOVER_INVALID_STATE");
    }

    [Fact]
    public async Task Given_CaseNotYetReleased_When_ExecutorCompletes_Then_InvalidStateConflict()
    {
        var a = await ArrangeAsync(HandoverRequestStatus.Approved);

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/executor/cases/{a.RequestId}/complete", null, a.ExecutorToken), 409, "HANDOVER_INVALID_STATE");
        await WithDbAsync(async db =>
            Assert.Equal(HandoverRequestStatus.Approved, (await db.HandoverRequests.SingleAsync(r => r.RequestId == a.RequestId)).Status));
    }

    [Fact]
    public async Task Given_OtherExecutor_When_Complete_Then_404AndNothingChanges()
    {
        var a = await ArrangeAsync();
        var (_, otherToken) = await SeedAndLoginAsync("Pham Minh Khoa", "otherexec", RoleNames.Executor);

        Assert.Equal(HttpStatusCode.NotFound, (await PostJsonAsync($"/api/v1/executor/cases/{a.RequestId}/complete", null, otherToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostJsonAsync("/api/v1/executor/cases/999999/complete", null, a.ExecutorToken)).StatusCode);
        await WithDbAsync(async db =>
        {
            Assert.Equal(HandoverRequestStatus.In_Progress, (await db.HandoverRequests.SingleAsync(r => r.RequestId == a.RequestId)).Status);
            Assert.Equal(VaultStatus.Released, (await db.DigitalVaults.SingleAsync(v => v.VaultId == a.Vault.VaultId)).Status);
        });
    }

    [Fact]
    public async Task Given_NonExecutorRoles_When_Complete_Then_403Or401_AndTooLongNoteIs400()
    {
        var a = await ArrangeAsync();
        var path = $"/api/v1/executor/cases/{a.RequestId}/complete";

        Assert.Equal(HttpStatusCode.Forbidden, (await PostJsonAsync(path, null, a.OwnerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostJsonAsync(path, null, a.Ben1Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostJsonAsync(path, null)).StatusCode);
        await AssertProblemAsync(await PostJsonAsync(path, new { note = new string('x', 1001) }, a.ExecutorToken), 400, "VALIDATION_FAILED");
    }
}
