using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>Owner dashboard, readiness, vault beneficiaries, and the notification inbox.</summary>
public sealed class OwnerOverviewAndNotificationsIntegrationTests : HandoverIntegrationTestBase
{
    [Fact]
    public async Task Given_OwnerWithVault_When_DashboardAndReadiness_Then_ReportsCountsAndChecklist()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Nguyen Van An", "owner", RoleNames.Owner);
        var (ben, _) = await SeedAndLoginAsync("Hoang Gia Huy", "ben", RoleNames.Beneficiary);
        var (_, otherOwnerToken) = await SeedAndLoginAsync("Other Owner", "owner2", RoleNames.Owner);
        var vault = await SeedVaultAsync(owner.UserId, "An Primary Vault", [(ben.UserId, 60m)]);

        var dashboard = await JsonAsync(await GetAsync("/api/v1/owner/dashboard", ownerToken));
        Assert.Equal(1, dashboard.GetProperty("vaultCount").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("assetCount").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("allocation").GetProperty("partially").GetInt32());
        Assert.Equal(0, dashboard.GetProperty("allocation").GetProperty("fully").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("beneficiaryCount").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("executor").GetProperty("vaultsWithoutExecutor").GetInt32());
        Assert.Equal(90, dashboard.GetProperty("proofOfLife").GetProperty("intervalDays").GetInt32());

        var otherDashboard = await JsonAsync(await GetAsync("/api/v1/owner/dashboard", otherOwnerToken));
        Assert.Equal(0, otherDashboard.GetProperty("vaultCount").GetInt32());
        Assert.Equal(0, otherDashboard.GetProperty("assetCount").GetInt32());

        var readiness = await JsonAsync(await GetAsync($"/api/v1/vaults/{vault.VaultId}/readiness", ownerToken));
        Assert.False(readiness.GetProperty("isReady").GetBoolean());
        var passed = readiness.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("code").GetString()!, i => i.GetProperty("passed").GetBoolean());
        Assert.True(passed["HAS_ASSETS"]);
        Assert.False(passed["ASSETS_FULLY_ALLOCATED"]);
        Assert.True(passed["BENEFICIARIES_ACTIVE"]);
        Assert.False(passed["HAS_EXECUTOR"]);

        await AssertProblemAsync(await GetAsync($"/api/v1/vaults/{vault.VaultId}/readiness", otherOwnerToken), 404, "NOT_FOUND");
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/owner/dashboard")).StatusCode);
    }

    [Fact]
    public async Task Given_VaultBeneficiaries_When_ListAndRemove_Then_RevokesTheirAllocationsAndHidesFromOtherOwners()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Nguyen Van An", "owner", RoleNames.Owner);
        var (ben, benToken) = await SeedAndLoginAsync("Hoang Gia Huy", "ben", RoleNames.Beneficiary);
        var (ben2, _) = await SeedAndLoginAsync("Bui Thanh Thao", "ben2", RoleNames.Beneficiary);
        var (_, otherOwnerToken) = await SeedAndLoginAsync("Other Owner", "owner2", RoleNames.Owner);
        var vault = await SeedVaultAsync(owner.UserId, "An Primary Vault", [(ben.UserId, 60m), (ben2.UserId, 40m)]);

        var list = await JsonAsync(await GetAsync($"/api/v1/vaults/{vault.VaultId}/beneficiaries", ownerToken));
        Assert.Equal(2, list.GetArrayLength());
        Assert.Contains(list.EnumerateArray(), b => b.GetProperty("beneficiaryId").GetInt32() == ben.UserId && b.GetProperty("totalPercentage").GetDecimal() == 60m);

        await AssertProblemAsync(await GetAsync($"/api/v1/vaults/{vault.VaultId}/beneficiaries", otherOwnerToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await DeleteAsync($"/api/v1/vaults/{vault.VaultId}/beneficiaries/{ben.UserId}", otherOwnerToken), 404, "NOT_FOUND");

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"/api/v1/vaults/{vault.VaultId}/beneficiaries/{ben.UserId}", ownerToken)).StatusCode);
        await WithDbAsync(async db =>
        {
            Assert.Equal(BeneficiaryAssignmentStatus.Revoked, (await db.BeneficiaryAssignments.SingleAsync(b => b.BeneficiaryId == ben.UserId)).Status);
            Assert.Equal(BeneficiaryAssignmentStatus.Active, (await db.BeneficiaryAssignments.SingleAsync(b => b.BeneficiaryId == ben2.UserId)).Status);
            Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "Beneficiary.Removed" && l.UserId == owner.UserId && l.EntityId == vault.VaultId));
            Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "Allocation.Revoked" && l.UserId == owner.UserId));
        });
        Assert.Equal(1, (await JsonAsync(await GetAsync($"/api/v1/vaults/{vault.VaultId}/beneficiaries", ownerToken))).GetArrayLength());
        Assert.Equal(0, (await JsonAsync(await GetAsync("/api/v1/beneficiary/designations", benToken))).GetArrayLength());

        // Already removed (and a stranger): 404.
        await AssertProblemAsync(await DeleteAsync($"/api/v1/vaults/{vault.VaultId}/beneficiaries/{ben.UserId}", ownerToken), 404, "NOT_FOUND");
    }

    [Fact]
    public async Task Given_OpenHandover_When_RemoveBeneficiary_Then_409HandoverInProgress()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Nguyen Van An", "owner", RoleNames.Owner);
        var (ben, _) = await SeedAndLoginAsync("Hoang Gia Huy", "ben", RoleNames.Beneficiary);
        var vault = await SeedVaultAsync(owner.UserId, "An Primary Vault", [(ben.UserId, 100m)]);
        await WithDbAsync(async db =>
        {
            db.HandoverRequests.Add(new HandoverRequest
            {
                VaultId = vault.VaultId,
                CaseNumber = $"HC-{Guid.NewGuid():N}"[..20],
                RequestType = HandoverRequestType.ExecutorReport,
                Status = HandoverRequestStatus.Draft,
                InitiatedAt = Time.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await DeleteAsync($"/api/v1/vaults/{vault.VaultId}/beneficiaries/{ben.UserId}", ownerToken), 409, "HANDOVER_IN_PROGRESS");
    }

    [Fact]
    public async Task Given_Notifications_When_ListReadAndReadAll_Then_OnlyOwnAreVisibleAndChangeable()
    {
        var (a, tokenA) = await SeedAndLoginAsync("User A", "usera", RoleNames.Owner);
        var (b, tokenB) = await SeedAndLoginAsync("User B", "userb", RoleNames.Beneficiary);
        var ids = await WithDbAsync(async db =>
        {
            var rows = new[]
            {
                new Notification { UserId = a.UserId, Type = "T", Title = "A1", Message = "m" },
                new Notification { UserId = a.UserId, Type = "T", Title = "A2", Message = "m" },
                new Notification { UserId = b.UserId, Type = "T", Title = "B1", Message = "m" },
            };
            db.Notifications.AddRange(rows);
            await db.SaveChangesAsync();
            return rows.Select(r => r.NotificationId).ToArray();
        });

        var listA = await JsonAsync(await GetAsync("/api/v1/notifications", tokenA));
        Assert.Equal(2, listA.GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain("B1", listA.GetRawText());
        Assert.Equal(2, (await JsonAsync(await GetAsync("/api/v1/notifications/unread-count", tokenA))).GetProperty("count").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await PostJsonAsync($"/api/v1/notifications/{ids[0]}/read", null, tokenA)).StatusCode);
        Assert.Equal(1, (await JsonAsync(await GetAsync("/api/v1/notifications/unread-count", tokenA))).GetProperty("count").GetInt32());
        Assert.Equal(1, (await JsonAsync(await GetAsync("/api/v1/notifications?isRead=false", tokenA))).GetProperty("totalCount").GetInt32());
        Assert.Equal(1, (await JsonAsync(await GetAsync("/api/v1/notifications?isRead=true", tokenA))).GetProperty("totalCount").GetInt32());

        // Someone else's notification: 404, and it stays unread.
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/notifications/{ids[2]}/read", null, tokenA), 404, "NOT_FOUND");
        Assert.Equal(1, (await JsonAsync(await GetAsync("/api/v1/notifications/unread-count", tokenB))).GetProperty("count").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await PostJsonAsync("/api/v1/notifications/read-all", null, tokenA)).StatusCode);
        Assert.Equal(0, (await JsonAsync(await GetAsync("/api/v1/notifications/unread-count", tokenA))).GetProperty("count").GetInt32());
        Assert.Equal(1, (await JsonAsync(await GetAsync("/api/v1/notifications/unread-count", tokenB))).GetProperty("count").GetInt32());
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/notifications")).StatusCode);
    }
}
