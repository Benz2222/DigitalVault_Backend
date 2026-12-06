using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.Integration.Handover;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Admin;

public sealed class AdminWorkflowIntegrationTests : HandoverIntegrationTestBase
{
    [Fact]
    public async Task NonAdmin_IsRejectedWith403_OnAdminEndpoints()
    {
        var (_, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);

        await AssertProblemAsync(await GetAsync("/api/v1/admin/users", ownerToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await GetAsync("/api/v1/admin/stats", ownerToken), 403, "FORBIDDEN");
        await AssertProblemAsync(await GetAsync("/api/v1/admin/audit-logs", ownerToken), 403, "FORBIDDEN");
    }

    [Fact]
    public async Task Admin_CanProvisionUser_UpdatePolicies_InterveneInHandover_AndInspectAuditLogs()
    {
        var (_, adminToken) = await SeedAndLoginAsync("Sys Admin", "admin", RoleNames.Admin);
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (exec1, exec1Token) = await SeedAndLoginAsync("Exec 1", "exec1", RoleNames.Executor);
        var (exec2, _) = await SeedAndLoginAsync("Exec 2", "exec2", RoleNames.Executor);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        // 1. Provision LegalVerifier via POST /api/v1/admin/users
        var createResp = await PostJsonAsync("/api/v1/admin/users", new
        {
            fullName = "Provisioned Verifier",
            email = "prov.ver@test.dev",
            role = RoleNames.LegalVerifier,
            profile = new { maxActiveCases = 4, isAcceptingCases = true, licenseNumber = "LIC-001", organization = "NotaryOrg" },
        }, adminToken);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var createdUser = await JsonAsync(createResp);
        var createdId = createdUser.GetProperty("userId").GetInt32();
        Assert.Equal(4, createdUser.GetProperty("professionalProfile").GetProperty("maxActiveCases").GetInt32());

        // 2. Policy & RBAC & Integration endpoints
        var rbacResp = await GetAsync("/api/v1/admin/rbac-matrix", adminToken);
        Assert.Equal(HttpStatusCode.OK, rbacResp.StatusCode);

        var encUpdateResp = await PutJsonAsync("/api/v1/admin/settings/encryption", new
        {
            activeKekVersion = 2,
            keyRotationDays = 45,
            enforceAtRestEncryption = true,
        }, adminToken);
        Assert.Equal(HttpStatusCode.OK, encUpdateResp.StatusCode);

        var checkIntResp = await PostJsonAsync("/api/v1/admin/integrations/digital-signature/check", null, adminToken);
        Assert.Equal(HttpStatusCode.OK, checkIntResp.StatusCode);
        Assert.True((await JsonAsync(checkIntResp)).GetProperty("healthy").GetBoolean());

        // 3. Handover intervention: open case -> Admin reassigns executor -> Admin cancels case
        var vault = await SeedVaultAsync(owner.UserId, "Admin Test Vault", [(ben.UserId, 100.00m)]);
        var nomResp = await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = exec1.UserId }, ownerToken);
        var assignmentId = (await JsonAsync(nomResp)).GetProperty("assignmentId").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, exec1Token)).StatusCode);

        var openResp = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, exec1Token);
        Assert.Equal(HttpStatusCode.Created, openResp.StatusCode);
        var caseId = (await JsonAsync(openResp)).GetProperty("caseId").GetInt32();

        var reassignResp = await PostJsonAsync($"/api/v1/admin/handover-cases/{caseId}/reassign-executor", new
        {
            executorUserId = exec2.UserId,
            reason = "Emergency reassignment",
        }, adminToken);
        Assert.Equal(HttpStatusCode.OK, reassignResp.StatusCode);
        Assert.Equal("Pending_Executor", (await JsonAsync(reassignResp)).GetProperty("status").GetString());

        var cancelResp = await PostJsonAsync($"/api/v1/admin/handover-cases/{caseId}/cancel", new
        {
            reason = "Administrative hold",
        }, adminToken);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        Assert.Equal("Cancelled", (await JsonAsync(cancelResp)).GetProperty("status").GetString());

        await WithDbAsync(async db =>
        {
            var dbVault = await db.DigitalVaults.SingleAsync(v => v.VaultId == vault.VaultId);
            Assert.Equal(VaultStatus.Active, dbVault.Status);
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.AdminCaseCancelled && a.EntityId == caseId));
            Assert.NotNull(await db.ProfessionalProfiles.SingleOrDefaultAsync(p => p.UserId == createdId));
        });

        var auditResp = await GetAsync("/api/v1/admin/audit-logs?action=Admin.CaseCancelled", adminToken);
        Assert.Equal(HttpStatusCode.OK, auditResp.StatusCode);
        Assert.Equal(1, (await JsonAsync(auditResp)).GetProperty("totalCount").GetInt32());
    }
}
