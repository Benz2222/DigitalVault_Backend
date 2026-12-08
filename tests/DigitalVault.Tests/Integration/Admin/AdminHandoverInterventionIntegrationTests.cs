using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Admin;

/// <summary>Admin handover intervention: list/detail, reassign executor/verifier, cancel (state machine + side effects).</summary>
public sealed class AdminHandoverInterventionIntegrationTests : AdminIntegrationTestBase
{
    // ------------------------------------------------------------ list/detail

    [Fact]
    public async Task Given_OpenCase_When_AdminListsAndFilters_Then_CaseReturned_WithPagingAndStatusFilter()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();

        var all = await JsonAsync(await GetAsync($"{Base}/handover-cases", adminToken));
        Assert.Equal(1, all.GetProperty("totalCount").GetInt32());
        var item = all.GetProperty("items")[0];
        Assert.Equal(setup.CaseId, item.GetProperty("caseId").GetInt32());
        Assert.Equal("Draft", Str(item, "status"));
        Assert.Equal(setup.Executor.UserId, item.GetProperty("executorId").GetInt32());
        Assert.Equal(setup.Owner.UserId, item.GetProperty("ownerId").GetInt32());

        var draft = await JsonAsync(await GetAsync($"{Base}/handover-cases?status=draft", adminToken));
        Assert.Equal(1, draft.GetProperty("totalCount").GetInt32());
        var cancelled = await JsonAsync(await GetAsync($"{Base}/handover-cases?status=Cancelled", adminToken));
        Assert.Equal(0, cancelled.GetProperty("totalCount").GetInt32());

        var emptyPage = await JsonAsync(await GetAsync($"{Base}/handover-cases?page=2&pageSize=1", adminToken));
        Assert.Equal(1, emptyPage.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, emptyPage.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Given_InvalidListQuery_When_ListingCases_Then_400()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var failures = new List<string>();
        foreach (var query in new[] { "status=Bogus", "status=3", "page=0", "pageSize=0", "pageSize=101" })
        {
            var resp = await GetAsync($"{Base}/handover-cases?{query}", adminToken);
            if (resp.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{query} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public async Task Given_Case_When_AdminGetsDetail_Then_NoSecretsOrOwnerInstructions_And404ForUnknown()
    {
        var (_, adminToken) = await SeedAdminAsync();
        await SeedAndLoginAsync("Verifier", "ver", RoleNames.LegalVerifier);
        var setup = await OpenDraftCaseAsync();
        await SubmitForLegalAsync(setup);

        var resp = await GetAsync($"{Base}/handover-cases/{setup.CaseId}", adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var raw = await resp.Content.ReadAsStringAsync();
        var body = await JsonAsync(resp);
        Assert.Equal("Pending_Legal", Str(body, "status"));
        Assert.Equal("Verifier", Str(body, "currentVerifierName"));
        Assert.True(body.GetProperty("currentVerifierId").GetInt32() > 0);
        Assert.Equal(1, body.GetProperty("documents").GetArrayLength());
        Assert.Equal(1, body.GetProperty("reviews").GetArrayLength());
        var review = body.GetProperty("reviews")[0];
        Assert.Equal("Verifier", Str(review, "verifierName"));
        Assert.Equal(body.GetProperty("currentVerifierId").GetInt32(), review.GetProperty("verifierId").GetInt32());
        Assert.True(body.GetProperty("timeline").GetArrayLength() >= 2);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, body.GetProperty("vaultHandoverInstructions").ValueKind);

        foreach (var secret in new[] { "top-secret", "Deliver sealed instructions", "Follow asset handover steps", "encryptedPayload", "storagePath", "passwordHash" })
        {
            Assert.DoesNotContain(secret, raw, StringComparison.OrdinalIgnoreCase);
        }

        await AssertProblemAsync(await GetAsync($"{Base}/handover-cases/999999", adminToken), 404, "NOT_FOUND");
    }

    // -------------------------------------------------------- reassign executor

    [Fact]
    public async Task Given_DraftCase_When_AdminReassignsToEligibleExecutor_Then_NewPendingAssignment_OldReplaced_Audited_Notified()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();
        var (exec2, exec2Token) = await SeedAndLoginAsync("Exec Two", "exec2", RoleNames.Executor);

        var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-executor",
            new { executorUserId = exec2.UserId, reason = "Original executor unreachable" }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var body = await JsonAsync(resp);
        Assert.Equal("Pending_Executor", Str(body, "status"));
        Assert.Equal(exec2.UserId, body.GetProperty("executorId").GetInt32());
        Assert.Equal("Exec Two", Str(body, "executorName"));

        await WithDbAsync(async db =>
        {
            var assignments = await db.ExecutorAssignments.AsNoTracking().Where(a => a.VaultId == setup.Vault.VaultId).OrderBy(a => a.ExecutorAssignmentId).ToListAsync();
            Assert.Equal(2, assignments.Count);
            Assert.Equal(ExecutorAssignmentStatus.Replaced, assignments[0].Status);
            Assert.NotNull(assignments[0].EndedAt);
            Assert.Equal("Original executor unreachable", assignments[0].EndReason);
            Assert.Equal(ExecutorAssignmentStatus.Pending, assignments[1].Status);
            Assert.Equal(ExecutorAssignmentMethod.AdminReassigned, assignments[1].AssignmentMethod);
            Assert.Equal(exec2.UserId, assignments[1].ExecutorId);
            Assert.Equal(admin.UserId, assignments[1].AssignedByUserId);

            var history = await db.HandoverStatusHistories.AsNoTracking().Where(h => h.RequestId == setup.CaseId).OrderBy(h => h.HistoryId).ToListAsync();
            var last = history[^1];
            Assert.Equal("AdminReassignExecutor", last.Action);
            Assert.Equal(HandoverRequestStatus.Draft, last.FromStatus);
            Assert.Equal(HandoverRequestStatus.Pending_Executor, last.ToStatus);
            Assert.Equal(admin.UserId, last.ActorUserId);
            Assert.Equal(RoleNames.Admin, last.ActorRole);
            Assert.Equal("Original executor unreachable", last.Reason);

            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == exec2.UserId && n.Type == "ExecutorAssigned"));
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == setup.Executor.UserId && n.Type == "ExecutorReassigned"));
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == setup.Owner.UserId && n.Type == "HandoverExecutorReassigned"));
        });

        Assert.Equal(admin.UserId, Assert.Single(await AuditsAsync(AuditActions.AdminCaseReassigned)).UserId);
        Assert.Single(await AuditsAsync(AuditActions.ExecutorReassigned));
        Assert.True(Mail.CountFor(exec2.Email) >= 1);

        // The previous executor loses access to the case; the new one accepts the case (Pending_Executor -> Draft).
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/executor/cases/{setup.CaseId}", setup.ExecutorToken)).StatusCode);
        await AssertStatusAsync(await PostJsonAsync($"/api/v1/executor/cases/{setup.CaseId}/accept", null, exec2Token), HttpStatusCode.OK);
        Assert.Equal(HandoverRequestStatus.Draft, await CaseStatusAsync(setup.CaseId));
    }

    [Fact]
    public async Task Given_NoExecutorSpecified_When_AdminReassigns_Then_RandomPickIsFromEligibleOnly()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();
        var (eligible, _) = await SeedAndLoginAsync("Eligible", "eligible", RoleNames.Executor);
        // Ineligible Executor-role accounts that must never be picked.
        var (locked, _) = await SeedAndLoginAsync("Locked Exec", "lockedexec", RoleNames.Executor);
        var (notAccepting, _) = await SeedAndLoginAsync("Busy Exec", "busyexec", RoleNames.Executor);
        var (nonExecutor, _) = await SeedAndLoginAsync("Plain Owner", "plainowner", RoleNames.Owner);
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.UserId == locked.UserId)).Status = UserStatus.Locked;
            db.ProfessionalProfiles.Add(new DigitalVault.DAL.Entities.ProfessionalProfile
            {
                UserId = notAccepting.UserId,
                ProfessionType = ProfessionalType.Executor,
                MaxActiveCases = 5,
                IsAcceptingCases = false,
            });
            await db.SaveChangesAsync();
        });

        var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-executor", new { reason = "Auto pick" }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var body = await JsonAsync(resp);
        Assert.Equal(eligible.UserId, body.GetProperty("executorId").GetInt32());
        Assert.NotEqual(setup.Executor.UserId, body.GetProperty("executorId").GetInt32());
        Assert.NotEqual(nonExecutor.UserId, body.GetProperty("executorId").GetInt32());
    }

    [Fact]
    public async Task Given_NoEligibleReplacement_When_AdminReassignsRandomly_Then_422_AndNothingChanged()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();

        var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-executor", new { reason = "Nobody else" }, adminToken);

        await AssertProblemAsync(resp, 422, "NO_ELIGIBLE_EXECUTOR");
        await AssertCaseUntouchedAsync(setup);
    }

    [Fact]
    public async Task Given_IneligibleTargets_When_AdminReassignsExplicitly_Then_422_AndNoPartialWrites()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();

        var (benOnly, _) = await SeedAndLoginAsync("Ben Only", "benonly", RoleNames.Beneficiary);
        var (verifierOnly, _) = await SeedAndLoginAsync("Verifier Only", "veronly", RoleNames.LegalVerifier);
        var (lockedExec, _) = await SeedAndLoginAsync("Locked Exec", "lockedexec", RoleNames.Executor);
        var (busyExec, _) = await SeedAndLoginAsync("Busy Exec", "busyexec", RoleNames.Executor);
        var (ownerExec, _) = await SeedAndLoginAsync("Owner Exec", "ownerexec", RoleNames.Executor);

        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.UserId == lockedExec.UserId)).Status = UserStatus.Locked;
            db.ProfessionalProfiles.Add(new DigitalVault.DAL.Entities.ProfessionalProfile
            {
                UserId = busyExec.UserId,
                ProfessionType = ProfessionalType.Executor,
                MaxActiveCases = 5,
                IsAcceptingCases = false,
            });

            // The vault owner also holds the Executor role; the vault beneficiary too.
            var executorRole = await db.Roles.SingleAsync(r => r.RoleName == RoleNames.Executor);
            (await db.Users.Include(u => u.Roles).SingleAsync(u => u.UserId == setup.Owner.UserId)).Roles.Add(executorRole);
            (await db.Users.Include(u => u.Roles).SingleAsync(u => u.UserId == setup.Beneficiary.UserId)).Roles.Add(executorRole);
            await db.SaveChangesAsync();
        });

        var targets = new (string Name, int UserId)[]
        {
            ("beneficiary-only role", benOnly.UserId),
            ("legal verifier only", verifierOnly.UserId),
            ("locked executor", lockedExec.UserId),
            ("not accepting cases", busyExec.UserId),
            ("vault owner", setup.Owner.UserId),
            ("vault beneficiary", setup.Beneficiary.UserId),
            ("same (current) executor", setup.Executor.UserId),
            ("non-existent user", 999999),
        };

        var failures = new List<string>();
        foreach (var (name, userId) in targets)
        {
            var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-executor",
                new { executorUserId = userId, reason = "try" }, adminToken);
            if ((int)resp.StatusCode != 422)
            {
                failures.Add($"{name}: expected 422 got {(int)resp.StatusCode} {await resp.Content.ReadAsStringAsync()}");
            }
            else if (Str(await JsonAsync(resp), "code") != "EXECUTOR_NOT_ELIGIBLE")
            {
                failures.Add($"{name}: wrong code");
            }
        }

        Assert.Empty(failures);
        await AssertCaseUntouchedAsync(setup);
    }

    [Fact]
    public async Task Given_InvalidReasonOrBody_When_ReassigningExecutor_Then_400()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();
        var (exec2, _) = await SeedAndLoginAsync("Exec Two", "exec2", RoleNames.Executor);
        var url = $"{Base}/handover-cases/{setup.CaseId}/reassign-executor";

        await AssertValidationAsync(await PostJsonAsync(url, new { executorUserId = exec2.UserId, reason = "" }, adminToken), "reason");
        await AssertValidationAsync(await PostJsonAsync(url, new { executorUserId = exec2.UserId, reason = "   " }, adminToken), "reason");
        await AssertValidationAsync(await PostJsonAsync(url, new { executorUserId = exec2.UserId, reason = new string('r', 1001) }, adminToken), "reason");
        await AssertValidationAsync(await PostJsonAsync(url, new { executorUserId = exec2.UserId }, adminToken), "reason");
        await AssertCaseUntouchedAsync(setup);
    }

    [Fact]
    public async Task Given_CaseInForbiddenStates_When_AdminReassignsExecutor_Then_409_InvalidState()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();
        var (exec2, _) = await SeedAndLoginAsync("Exec Two", "exec2", RoleNames.Executor);

        var forbidden = new[]
        {
            HandoverRequestStatus.Pending_Legal, HandoverRequestStatus.Approved, HandoverRequestStatus.In_Progress,
            HandoverRequestStatus.Completed, HandoverRequestStatus.Rejected, HandoverRequestStatus.Declined, HandoverRequestStatus.Cancelled,
        };

        var failures = new List<string>();
        foreach (var status in forbidden)
        {
            await SetCaseStatusAsync(setup.CaseId, status);
            var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-executor",
                new { executorUserId = exec2.UserId, reason = "nope" }, adminToken);
            if ((int)resp.StatusCode != 409 || Str(await JsonAsync(resp), "code") != "HANDOVER_INVALID_STATE")
            {
                failures.Add($"{status}: got {(int)resp.StatusCode}");
            }

            if (await CaseStatusAsync(setup.CaseId) != status)
            {
                failures.Add($"{status}: status changed");
            }
        }

        Assert.Empty(failures);
        Assert.Equal(1, await WithDbAsync(db => db.ExecutorAssignments.CountAsync(a => a.VaultId == setup.Vault.VaultId)));
        Assert.Empty(await AuditsAsync(AuditActions.AdminCaseReassigned));
    }

    [Fact]
    public async Task Given_AdditionalInfoCase_When_AdminReassignsExecutor_Then_BackToPendingExecutor()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();
        var (exec2, _) = await SeedAndLoginAsync("Exec Two", "exec2", RoleNames.Executor);
        await SetCaseStatusAsync(setup.CaseId, HandoverRequestStatus.Additional_Info);

        var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-executor",
            new { executorUserId = exec2.UserId, reason = "more info needed" }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        Assert.Equal("Pending_Executor", Str(await JsonAsync(resp), "status"));
    }

    [Fact]
    public async Task Given_UnknownCase_When_AdminReassignsOrCancels_Then_404()
    {
        var (_, adminToken) = await SeedAdminAsync();

        await AssertProblemAsync(await PostJsonAsync($"{Base}/handover-cases/999999/reassign-executor", new { reason = "x" }, adminToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/handover-cases/999999/reassign-verifier", new { reason = "x" }, adminToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/handover-cases/999999/cancel", new { reason = "x" }, adminToken), 404, "NOT_FOUND");
    }

    // -------------------------------------------------------- reassign verifier

    [Fact]
    public async Task Given_PendingLegalCase_When_AdminReassignsVerifier_Then_OtherVerifierAssigned_Audited_Notified()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var ver1 = await SeedAndLoginAsync("Verifier One", "ver1", RoleNames.LegalVerifier);
        var ver2 = await SeedAndLoginAsync("Verifier Two", "ver2", RoleNames.LegalVerifier);
        var setup = await OpenDraftCaseAsync();
        await SubmitForLegalAsync(setup);
        var original = await PendingVerifierIdAsync(setup.CaseId);
        var other = original == ver1.User.UserId ? ver2 : ver1;
        var originalPair = original == ver1.User.UserId ? ver1 : ver2;

        var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-verifier", new { reason = "Conflict of interest" }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        Assert.Equal("Pending_Legal", Str(await JsonAsync(resp), "status"));
        Assert.Equal(other.User.UserId, await PendingVerifierIdAsync(setup.CaseId));

        var detailAfter = await JsonAsync(await GetAsync($"{Base}/handover-cases/{setup.CaseId}", adminToken));
        Assert.Equal(other.User.UserId, detailAfter.GetProperty("currentVerifierId").GetInt32());
        Assert.Equal(other.User.FullName, Str(detailAfter, "currentVerifierName"));

        await WithDbAsync(async db =>
        {
            var v = await db.LegalVerifications.AsNoTracking().SingleAsync(x => x.RequestId == setup.CaseId && x.Status == LegalVerificationStatus.Pending);
            Assert.Equal(VerifierAssignmentMethod.AdminReassigned, v.AssignmentMethod);
            Assert.Equal(admin.UserId, v.AssignedByUserId);

            var last = await db.HandoverStatusHistories.AsNoTracking().Where(h => h.RequestId == setup.CaseId).OrderByDescending(h => h.HistoryId).FirstAsync();
            Assert.Equal("AdminReassignVerifier", last.Action);
            Assert.Equal(HandoverRequestStatus.Pending_Legal, last.FromStatus);
            Assert.Equal(HandoverRequestStatus.Pending_Legal, last.ToStatus);
            Assert.Equal("Conflict of interest", last.Reason);

            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == other.User.UserId && n.Type == "LegalVerificationAssigned"));
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == original && n.Type == "LegalVerifierReassigned"));
        });

        Assert.Single(await AuditsAsync(AuditActions.AdminCaseReassigned));
        Assert.Single(await AuditsAsync(AuditActions.LegalVerifierReassigned));

        // New verifier can open the case; the previous one no longer can.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"/api/v1/legal/cases/{setup.CaseId}", other.Token)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await GetAsync($"/api/v1/legal/cases/{setup.CaseId}", originalPair.Token)).StatusCode);
    }

    [Fact]
    public async Task Given_SingleVerifier_When_AdminReassignsVerifier_Then_422_NoEligibleReplacement_AndUnchanged()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var ver = await SeedAndLoginAsync("Only Verifier", "ver", RoleNames.LegalVerifier);
        var setup = await OpenDraftCaseAsync();
        await SubmitForLegalAsync(setup);

        var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-verifier", new { reason = "swap" }, adminToken);

        await AssertProblemAsync(resp, 422, "NO_ELIGIBLE_LEGAL_VERIFIER");
        Assert.Equal(ver.User.UserId, await PendingVerifierIdAsync(setup.CaseId));
        Assert.Empty(await AuditsAsync(AuditActions.AdminCaseReassigned));
    }

    [Fact]
    public async Task Given_LockedOrNonVerifierAccounts_When_AdminReassignsVerifier_Then_TheyAreNeverChosen()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var ver = await SeedAndLoginAsync("Assigned Verifier", "ver", RoleNames.LegalVerifier);
        var locked = await SeedAndLoginAsync("Locked Verifier", "lockedver", RoleNames.LegalVerifier);
        await SeedAndLoginAsync("Exec Not Verifier", "execonly", RoleNames.Executor);
        var setup = await OpenDraftCaseAsync();
        await SubmitForLegalAsync(setup);
        var assigned = await PendingVerifierIdAsync(setup.CaseId);
        Assert.Contains(assigned, new[] { ver.User.UserId, locked.User.UserId });

        // Lock the verifier that was NOT assigned: it is the only candidate, but it is locked.
        var notAssigned = assigned == ver.User.UserId ? locked.User.UserId : ver.User.UserId;
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.UserId == notAssigned)).Status = UserStatus.Locked;
            await db.SaveChangesAsync();
        });

        var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-verifier", new { reason = "swap" }, adminToken);

        await AssertProblemAsync(resp, 422, "NO_ELIGIBLE_LEGAL_VERIFIER");
        Assert.Equal(assigned, await PendingVerifierIdAsync(setup.CaseId));
    }

    [Fact]
    public async Task Given_CaseNotPendingLegal_When_AdminReassignsVerifier_Then_409_AndInvalidReason400()
    {
        var (_, adminToken) = await SeedAdminAsync();
        await SeedAndLoginAsync("Verifier One", "ver1", RoleNames.LegalVerifier);
        await SeedAndLoginAsync("Verifier Two", "ver2", RoleNames.LegalVerifier);
        var setup = await OpenDraftCaseAsync();
        var url = $"{Base}/handover-cases/{setup.CaseId}/reassign-verifier";

        await AssertProblemAsync(await PostJsonAsync(url, new { reason = "x" }, adminToken), 409, "HANDOVER_INVALID_STATE");

        foreach (var status in new[] { HandoverRequestStatus.Approved, HandoverRequestStatus.Completed, HandoverRequestStatus.Cancelled, HandoverRequestStatus.Additional_Info })
        {
            await SetCaseStatusAsync(setup.CaseId, status);
            await AssertProblemAsync(await PostJsonAsync(url, new { reason = "x" }, adminToken), 409, "HANDOVER_INVALID_STATE");
        }

        await AssertValidationAsync(await PostJsonAsync(url, new { reason = "" }, adminToken), "reason");
    }

    // ------------------------------------------------------------------ cancel

    [Fact]
    public async Task Given_DraftCase_When_AdminCancels_Then_Cancelled_VaultActive_Audited_PartiesNotified()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();
        Assert.Equal(VaultStatus.UnderHandover, await VaultStatusAsync(setup.Vault.VaultId));

        var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = "  Owner is alive  " }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var body = await JsonAsync(resp);
        Assert.Equal("Cancelled", Str(body, "status"));
        Assert.Equal("Owner is alive", Str(body, "cancelReason"));
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, body.GetProperty("cancelledAt").ValueKind);

        Assert.Equal(VaultStatus.Active, await VaultStatusAsync(setup.Vault.VaultId));
        await WithDbAsync(async db =>
        {
            var req = await db.HandoverRequests.AsNoTracking().SingleAsync(r => r.RequestId == setup.CaseId);
            Assert.Equal(admin.UserId, req.CancelledByUserId);

            var last = await db.HandoverStatusHistories.AsNoTracking().Where(h => h.RequestId == setup.CaseId).OrderByDescending(h => h.HistoryId).FirstAsync();
            Assert.Equal("AdminCancel", last.Action);
            Assert.Equal(HandoverRequestStatus.Draft, last.FromStatus);
            Assert.Equal(HandoverRequestStatus.Cancelled, last.ToStatus);
            Assert.Equal(RoleNames.Admin, last.ActorRole);

            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == setup.Owner.UserId && n.Type == "HandoverCancelled"));
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == setup.Executor.UserId && n.Type == "HandoverCancelled"));
        });

        var cancelled = Assert.Single(await AuditsAsync(AuditActions.AdminCaseCancelled));
        Assert.Equal(admin.UserId, cancelled.UserId);
        Assert.Equal(setup.CaseId, cancelled.EntityId);
        Assert.Single(await AuditsAsync(AuditActions.HandoverCancelled));
    }

    [Fact]
    public async Task Given_CancelledCase_When_AdminCancelsOrReassignsAgain_Then_409()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (exec2, _) = await SeedAndLoginAsync("Exec Two", "exec2", RoleNames.Executor);
        var setup = await OpenDraftCaseAsync();
        await AssertStatusAsync(await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = "first" }, adminToken), HttpStatusCode.OK);

        await AssertProblemAsync(await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = "second" }, adminToken), 409, "HANDOVER_INVALID_STATE");
        await AssertProblemAsync(
            await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-executor", new { executorUserId = exec2.UserId, reason = "x" }, adminToken),
            409, "HANDOVER_INVALID_STATE");

        Assert.Single(await AuditsAsync(AuditActions.AdminCaseCancelled));
    }

    [Fact]
    public async Task Given_TerminalCases_When_AdminCancels_Then_409_StatusUnchanged_NoAudit()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();

        var failures = new List<string>();
        foreach (var status in new[] { HandoverRequestStatus.Completed, HandoverRequestStatus.Rejected, HandoverRequestStatus.Declined, HandoverRequestStatus.Cancelled })
        {
            await SetCaseStatusAsync(setup.CaseId, status);
            var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = "try" }, adminToken);
            if ((int)resp.StatusCode != 409 || Str(await JsonAsync(resp), "code") != "HANDOVER_INVALID_STATE")
            {
                failures.Add($"{status}: got {(int)resp.StatusCode}");
            }

            if (await CaseStatusAsync(setup.CaseId) != status)
            {
                failures.Add($"{status}: status changed");
            }
        }

        Assert.Empty(failures);
        Assert.Empty(await AuditsAsync(AuditActions.AdminCaseCancelled));
        Assert.Equal(VaultStatus.UnderHandover, await VaultStatusAsync(setup.Vault.VaultId));
    }

    [Fact]
    public async Task Given_NonTerminalStates_When_AdminCancels_Then_AllowedFromEachOpenState()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();

        var failures = new List<string>();
        foreach (var status in new[]
        {
            HandoverRequestStatus.Pending_Executor, HandoverRequestStatus.Draft, HandoverRequestStatus.Pending_Legal,
            HandoverRequestStatus.Additional_Info, HandoverRequestStatus.Approved,
        })
        {
            await SetCaseStatusAsync(setup.CaseId, status);
            var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = $"cancel from {status}" }, adminToken);
            if (resp.StatusCode != HttpStatusCode.OK || await CaseStatusAsync(setup.CaseId) != HandoverRequestStatus.Cancelled)
            {
                failures.Add($"{status}: got {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public async Task Given_PendingLegalCase_When_AdminCancels_Then_VerifierNotified()
    {
        var (_, adminToken) = await SeedAdminAsync();
        await SeedAndLoginAsync("Verifier", "ver", RoleNames.LegalVerifier);
        var setup = await OpenDraftCaseAsync();
        await SubmitForLegalAsync(setup);
        var verifierId = await PendingVerifierIdAsync(setup.CaseId);

        await AssertStatusAsync(await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = "halt" }, adminToken), HttpStatusCode.OK);

        Assert.Equal(HandoverRequestStatus.Cancelled, await CaseStatusAsync(setup.CaseId));
        Assert.True(await WithDbAsync(db => db.Notifications.AnyAsync(n => n.UserId == verifierId && n.Type == "HandoverCancelled")));
    }

    [Fact]
    public async Task Given_ReleasedCase_When_AdminCancels_Then_GrantsCancelled_BeneficiaryNotified_VaultActive()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var ver = await SeedAndLoginAsync("Verifier", "ver", RoleNames.LegalVerifier);
        var setup = await OpenDraftCaseAsync();
        await SubmitForLegalAsync(setup);
        await ApproveAndReleaseAsync(setup, [ver], release: true);
        Assert.Equal(VaultStatus.Released, await VaultStatusAsync(setup.Vault.VaultId));
        Assert.Equal(1, await WithDbAsync(db => db.HandoverCases.CountAsync(c => c.RequestId == setup.CaseId && c.Status == HandoverCaseStatus.In_Progress)));

        var resp = await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = "False death report" }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        Assert.Equal(HandoverRequestStatus.Cancelled, await CaseStatusAsync(setup.CaseId));
        Assert.Equal(VaultStatus.Active, await VaultStatusAsync(setup.Vault.VaultId));
        await WithDbAsync(async db =>
        {
            var grants = await db.HandoverCases.AsNoTracking().Where(c => c.RequestId == setup.CaseId).ToListAsync();
            Assert.All(grants, g =>
            {
                Assert.Equal(HandoverCaseStatus.Cancelled, g.Status);
                Assert.NotNull(g.RevokedAt);
            });
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == setup.Beneficiary.UserId && n.Type == "InheritanceRevoked"));
        });
    }

    [Fact]
    public async Task Given_ClosedVault_When_AdminCancelsItsCase_Then_VaultStaysClosed()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();
        await WithDbAsync(async db =>
        {
            (await db.DigitalVaults.SingleAsync(v => v.VaultId == setup.Vault.VaultId)).Status = VaultStatus.Closed;
            await db.SaveChangesAsync();
        });

        await AssertStatusAsync(await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = "x" }, adminToken), HttpStatusCode.OK);

        Assert.Equal(VaultStatus.Closed, await VaultStatusAsync(setup.Vault.VaultId));
    }

    [Fact]
    public async Task Given_InvalidReason_When_Cancelling_Then_400_AndCaseUntouched()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();
        var url = $"{Base}/handover-cases/{setup.CaseId}/cancel";

        await AssertValidationAsync(await PostJsonAsync(url, new { reason = "" }, adminToken), "reason");
        await AssertValidationAsync(await PostJsonAsync(url, new { reason = " " }, adminToken), "reason");
        await AssertValidationAsync(await PostJsonAsync(url, new { reason = new string('r', 1001) }, adminToken), "reason");
        await AssertValidationAsync(await PostJsonAsync(url, new { }, adminToken), "reason");

        Assert.Equal(HandoverRequestStatus.Draft, await CaseStatusAsync(setup.CaseId));
        Assert.Empty(await AuditsAsync(AuditActions.AdminCaseCancelled));
    }

    // ----------------------------------------------------------------- helpers

    private Task SetCaseStatusAsync(int caseId, HandoverRequestStatus status)
        => WithDbAsync(async db =>
        {
            (await db.HandoverRequests.SingleAsync(r => r.RequestId == caseId)).Status = status;
            await db.SaveChangesAsync();
        });

    /// <summary>After a rejected intervention the case must look exactly like before: same status, executor, assignment, no audit.</summary>
    private async Task AssertCaseUntouchedAsync(CaseSetup setup)
    {
        await WithDbAsync(async db =>
        {
            var req = await db.HandoverRequests.AsNoTracking().SingleAsync(r => r.RequestId == setup.CaseId);
            Assert.Equal(HandoverRequestStatus.Draft, req.Status);
            Assert.Equal(setup.Executor.UserId, req.ExecutorId);

            var assignment = await db.ExecutorAssignments.AsNoTracking().SingleAsync(a => a.VaultId == setup.Vault.VaultId);
            Assert.Equal(setup.AssignmentId, assignment.ExecutorAssignmentId);
            Assert.Equal(ExecutorAssignmentStatus.Active, assignment.Status);
            Assert.Null(assignment.EndedAt);

            Assert.False(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.AdminCaseReassigned));
            Assert.False(await db.HandoverStatusHistories.AnyAsync(h => h.RequestId == setup.CaseId && h.Action == "AdminReassignExecutor"));
        });
    }
}
