using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.Integration.Handover;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Admin;

public sealed class AdminBugfixesAndUserManagementIntegrationTests : HandoverIntegrationTestBase
{
    [Fact]
    public async Task ReassignVerifier_SetsCandidatePoolSizeNull_AndDoesNotViolateDbCheckConstraint()
    {
        var (admin, adminToken) = await SeedAndLoginAsync("Sys Admin", "admin", RoleNames.Admin);
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner One", "owner", RoleNames.Owner);
        var (exec, execToken) = await SeedAndLoginAsync("Executor One", "exec", RoleNames.Executor);
        var (ver1, _) = await SeedAndLoginAsync("Verifier One", "ver1", RoleNames.LegalVerifier);
        var (ver2, _) = await SeedAndLoginAsync("Verifier Two", "ver2", RoleNames.LegalVerifier);
        var (ben, _) = await SeedAndLoginAsync("Beneficiary One", "ben", RoleNames.Beneficiary);

        var vault = await SeedVaultAsync(owner.UserId, "Verifier Reassign Vault", [(ben.UserId, 100.00m)]);

        var nomResp = await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = exec.UserId }, ownerToken);
        Assert.Equal(HttpStatusCode.OK, nomResp.StatusCode);
        var assignmentId = (await JsonAsync(nomResp)).GetProperty("assignmentId").GetInt32();

        Assert.Equal(HttpStatusCode.OK,
            (await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, execToken)).StatusCode);

        var openResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, execToken);
        Assert.Equal(HttpStatusCode.Created, openResp.StatusCode);
        var caseId = (await JsonAsync(openResp)).GetProperty("caseId").GetInt32();

        var certResp = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate",
            CreateSamplePdfBytes("death-cert"),
            "death-cert.pdf",
            "application/pdf",
            execToken);
        Assert.Equal(HttpStatusCode.Created, certResp.StatusCode);

        var submitResp = await PostJsonAsync(
            $"/api/v1/executor/cases/{caseId}/submit",
            new { note = "Ready for legal review" },
            execToken);
        Assert.Equal(HttpStatusCode.OK, submitResp.StatusCode);

        var initialVerifierId = await WithDbAsync(async db =>
            (await db.LegalVerifications.SingleAsync(v => v.RequestId == caseId && v.Status == LegalVerificationStatus.Pending)).VerifierId);

        var reassignResp = await PostJsonAsync(
            $"/api/v1/admin/handover-cases/{caseId}/reassign-verifier",
            new { reason = "Rebalancing legal workload" },
            adminToken);
        Assert.Equal(HttpStatusCode.OK, reassignResp.StatusCode);

        await WithDbAsync(async db =>
        {
            var verifications = await db.LegalVerifications
                .Where(v => v.RequestId == caseId)
                .ToListAsync();
            var pending = Assert.Single(verifications);
            Assert.NotEqual(initialVerifierId, pending.VerifierId);
            Assert.True(pending.VerifierId == ver1.UserId || pending.VerifierId == ver2.UserId);
            Assert.Equal(VerifierAssignmentMethod.AdminReassigned, pending.AssignmentMethod);
            Assert.Equal(admin.UserId, pending.AssignedByUserId);
            Assert.Null(pending.CandidatePoolSize);
        });
    }

    [Fact]
    public async Task UnlockUser_OnlyUnlocksLockedUsers_AndRejectsPendingVerification()
    {
        var (_, adminToken) = await SeedAndLoginAsync("Sys Admin", "admin", RoleNames.Admin);
        var pendingEmail = NewEmail("pending");

        var regResp = await PostJsonAsync("/api/v1/auth/register", new
        {
            fullName = "Unverified Owner",
            email = pendingEmail,
            password = DefaultPassword,
        });
        Assert.Equal(HttpStatusCode.Created, regResp.StatusCode);

        var pendingUserId = await WithDbAsync(async db =>
            (await db.Users.SingleAsync(u => u.Email == pendingEmail.ToLowerInvariant())).UserId);

        var unlockPendingResp = await PostJsonAsync($"/api/v1/admin/users/{pendingUserId}/unlock", null, adminToken);
        await AssertProblemAsync(unlockPendingResp, 409, "USER_NOT_LOCKED");

        await WithDbAsync(async db =>
        {
            var dbUser = await db.Users.SingleAsync(u => u.UserId == pendingUserId);
            Assert.Equal(UserStatus.PendingVerification, dbUser.Status);
        });

        var (activeUser, _) = await SeedAndLoginAsync("Active Owner", "active", RoleNames.Owner);
        var unlockActiveResp = await PostJsonAsync($"/api/v1/admin/users/{activeUser.UserId}/unlock", null, adminToken);
        await AssertProblemAsync(unlockActiveResp, 409, "USER_NOT_LOCKED");

        var lockResp = await PostJsonAsync(
            $"/api/v1/admin/users/{activeUser.UserId}/lock",
            new { reason = "Temporary security lock" },
            adminToken);
        Assert.Equal(HttpStatusCode.OK, lockResp.StatusCode);

        var unlockLockedResp = await PostJsonAsync($"/api/v1/admin/users/{activeUser.UserId}/unlock", null, adminToken);
        Assert.Equal(HttpStatusCode.OK, unlockLockedResp.StatusCode);
        Assert.Equal("Active", (await JsonAsync(unlockLockedResp)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ResolveSecurityAlert_ReturnsPopulatedResolvedByName()
    {
        var (admin, adminToken) = await SeedAndLoginAsync("Nguyen Admin Resolver", "admin", RoleNames.Admin);
        var (targetUser, _) = await SeedAndLoginAsync("Target Owner", "target", RoleNames.Owner);

        var alertId = await WithDbAsync(async db =>
        {
            var alert = new SecurityAlert
            {
                RuleCode = "BRUTE_FORCE_LOGIN",
                Severity = SecurityAlertSeverity.High,
                Status = SecurityAlertStatus.Open,
                UserId = targetUser.UserId,
                Details = "Simulated brute force threshold crossed",
                CreatedAt = Time.GetUtcNow().UtcDateTime,
            };
            db.SecurityAlerts.Add(alert);
            await db.SaveChangesAsync();
            return alert.AlertId;
        });

        var resolveResp = await PostJsonAsync(
            $"/api/v1/admin/security-alerts/{alertId}/resolve",
            new { note = "Verified with account owner" },
            adminToken);
        Assert.Equal(HttpStatusCode.OK, resolveResp.StatusCode);
        var dto = await JsonAsync(resolveResp);
        Assert.Equal("Resolved", dto.GetProperty("status").GetString());
        Assert.Equal(admin.UserId, dto.GetProperty("resolvedBy").GetInt32());
        Assert.Equal("Nguyen Admin Resolver", dto.GetProperty("resolvedByName").GetString());
    }

    [Fact]
    public async Task AdminUpdateUser_UpdatesNameAndEmail_RevokesSessions_AndEnforces404And409()
    {
        var (_, adminToken) = await SeedAndLoginAsync("Sys Admin", "admin", RoleNames.Admin);
        var (target, _) = await SeedAndLoginAsync("Original Name", "target", RoleNames.Owner);
        var (other, _) = await SeedAndLoginAsync("Other User", "other", RoleNames.Owner);

        // User does not exist -> 404
        var notFoundResp = await PutJsonAsync("/api/v1/admin/users/999999", new
        {
            fullName = "Ghost User",
            email = NewEmail("ghost"),
        }, adminToken);
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);

        // Duplicate email -> 409
        var dupResp = await PutJsonAsync($"/api/v1/admin/users/{target.UserId}", new
        {
            fullName = "Original Name",
            email = other.Email,
        }, adminToken);
        await AssertProblemAsync(dupResp, 409, "EMAIL_ALREADY_EXISTS");

        // Login as target before email change so we hold an active session/refresh token
        var loginResp = await PostJsonAsync("/api/v1/auth/login", new { email = target.Email, password = DefaultPassword });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var loginBody = await JsonAsync(loginResp);
        var oldAccessToken = loginBody.GetProperty("accessToken").GetString()!;
        var oldRefreshToken = loginBody.GetProperty("refreshToken").GetString()!;

        // Valid update
        var newEmail = NewEmail("updated.owner");
        var updateResp = await PutJsonAsync($"/api/v1/admin/users/{target.UserId}", new
        {
            fullName = "Updated Full Name",
            email = newEmail,
        }, adminToken);
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updatedDto = await JsonAsync(updateResp);
        Assert.Equal("Updated Full Name", updatedDto.GetProperty("fullName").GetString());
        Assert.Equal(newEmail.ToLowerInvariant(), updatedDto.GetProperty("email").GetString());

        // SecurityStamp rotated & refresh token revoked
        var oldMeResp = await GetAsync("/api/v1/me", oldAccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, oldMeResp.StatusCode);

        var oldRefreshResp = await PostJsonAsync("/api/v1/auth/refresh", new { refreshToken = oldRefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, oldRefreshResp.StatusCode);

        // User can log in with the new email
        var newLoginToken = await LoginTokenAsync(newEmail.ToLowerInvariant());
        Assert.False(string.IsNullOrWhiteSpace(newLoginToken));

        await WithDbAsync(async db =>
        {
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.AdminUserUpdated && a.EntityId == target.UserId));
        });
    }

    [Fact]
    public async Task AdminResetUserPassword_SendsOtpCodeAfterCommit_WithoutAcceptingPasswordInput()
    {
        var (_, adminToken) = await SeedAndLoginAsync("Sys Admin", "admin", RoleNames.Admin);
        var (target, _) = await SeedAndLoginAsync("Target Owner", "target", RoleNames.Owner);
        var (locked, _) = await SeedAndLoginAsync("Locked Owner", "locked", RoleNames.Owner);

        // User does not exist -> 404
        var notFoundResp = await PostJsonAsync("/api/v1/admin/users/999999/reset-password", null, adminToken);
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);

        // Non-Active user -> 409 USER_NOT_ACTIVE and no email sent
        Assert.Equal(HttpStatusCode.OK,
            (await PostJsonAsync($"/api/v1/admin/users/{locked.UserId}/lock", new { reason = "Locked" }, adminToken)).StatusCode);
        var lockedResetResp = await PostJsonAsync($"/api/v1/admin/users/{locked.UserId}/reset-password", null, adminToken);
        await AssertProblemAsync(lockedResetResp, 409, "USER_NOT_ACTIVE");
        Assert.Equal(0, Mail.CountFor(locked.Email));

        // Active user -> 204, OTP issued & email sent AFTER commit, user resets password via public auth endpoint
        var sentCountBefore = Mail.CountFor(target.Email);
        var resetResp = await PostJsonAsync($"/api/v1/admin/users/{target.UserId}/reset-password", null, adminToken);
        Assert.Equal(HttpStatusCode.NoContent, resetResp.StatusCode);
        Assert.Equal(sentCountBefore + 1, Mail.CountFor(target.Email));

        var otpCode = Mail.LastCodeFor(target.Email);
        const string newPassword = "Brand-New-Strong-Password-2026!";

        var completeResetResp = await PostJsonAsync("/api/v1/auth/password/reset", new
        {
            email = target.Email,
            code = otpCode,
            newPassword,
        });
        Assert.Equal(HttpStatusCode.NoContent, completeResetResp.StatusCode);

        // Old password no longer works; new password works
        var oldLoginResp = await PostJsonAsync("/api/v1/auth/login", new { email = target.Email, password = DefaultPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, oldLoginResp.StatusCode);

        var newLoginToken = await LoginTokenAsync(target.Email, newPassword);
        Assert.False(string.IsNullOrWhiteSpace(newLoginToken));

        await WithDbAsync(async db =>
        {
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.AdminPasswordResetRequested && a.EntityId == target.UserId));
        });
    }
}
