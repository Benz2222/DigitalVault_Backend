using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>Proof-of-life starts by itself: when the owner creates a vault, and via backfill for older owners.</summary>
public sealed class ProofOfLifeAutoStartIntegrationTests : HandoverIntegrationTestBase
{
    [Fact]
    public async Task CreatingAVault_CreatesTheProofOfLifeRow_WithDefaults_AndStartingNow()
    {
        var (owner, token) = await SeedAndLoginAsync("Owner", "pol", RoleNames.Owner);

        var response = await PostJsonAsync("/api/v1/vaults", new { name = "First", description = "d" }, token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var row = await WithDbAsync(db => db.ProofOfLives.SingleAsync(p => p.UserId == owner.UserId));
        Assert.Equal(90, row.FrequencyDays);
        Assert.Equal(30, row.GracePeriodDays);
        Assert.Equal(Time.GetUtcNow().UtcDateTime, row.LastPingAt);
        Assert.Equal(Time.GetUtcNow().UtcDateTime.AddDays(90), row.NextPingDue);
        Assert.Equal(ProofOfLifeStatus.Active, row.Status);
    }

    [Fact]
    public async Task CreatingAVault_WhenOwnerHasNoLiveVault_RestartsTheExistingRow_KeepingTheChosenIntervals()
    {
        var (owner, token) = await SeedAndLoginAsync("Owner", "pol2", RoleNames.Owner);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, token)).StatusCode);
        var before = await WithDbAsync(async db =>
        {
            var row = await db.ProofOfLives.SingleAsync(p => p.UserId == owner.UserId);
            row.FrequencyDays = 45;
            row.GracePeriodDays = 10;
            row.Status = ProofOfLifeStatus.Warning;
            row.MissedCount = 2;
            row.LastReminderSentAt = Time.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync();
            return row;
        });
        Time.Advance(TimeSpan.FromDays(100));
        token = await LoginTokenAsync(owner.Email);

        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "First" }, token)).StatusCode);

        var after = await WithDbAsync(db => db.ProofOfLives.SingleAsync(p => p.UserId == owner.UserId));
        var now = Time.GetUtcNow().UtcDateTime;
        Assert.Equal(before.CheckId, after.CheckId);
        Assert.Equal(45, after.FrequencyDays);
        Assert.Equal(10, after.GracePeriodDays);
        Assert.Equal(now, after.LastPingAt);
        Assert.Equal(now.AddDays(45), after.NextPingDue);
        Assert.Equal(ProofOfLifeStatus.Active, after.Status);
        Assert.Equal(0, after.MissedCount);
        Assert.Null(after.LastReminderSentAt);
    }

    [Fact]
    public async Task Monitor_BackfillsOwnersWithAnActiveVaultButNoRow_FromNow_WithoutOpeningACase_AndOnlyOnce()
    {
        var (owner, _) = await SeedAndLoginAsync("Owner", "old", RoleNames.Owner);
        var (ben, _) = await SeedAndLoginAsync("Ben", "oldben", RoleNames.Beneficiary);
        var vault = await SeedVaultAsync(owner.UserId, "Old Vault", [(ben.UserId, 100m)]);
        Assert.False(await WithDbAsync(db => db.ProofOfLives.AnyAsync(p => p.UserId == owner.UserId)));

        // Long after the vault was created: starting from "now", so nothing is overdue.
        Time.Advance(TimeSpan.FromDays(400));
        foreach (var expectedProcessed in new[] { 1, 0 }) // the backfill counts as one processed owner, the second run finds nothing
        {
            using var scope = Factory.Services.CreateScope();
            Assert.Equal(expectedProcessed, await scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>().ProcessDueAsync());
        }

        var row = await WithDbAsync(db => db.ProofOfLives.SingleAsync(p => p.UserId == owner.UserId));
        Assert.Equal(Time.GetUtcNow().UtcDateTime, row.LastPingAt);
        Assert.Equal(ProofOfLifeStatus.Active, row.Status);
        Assert.False(await WithDbAsync(db => db.HandoverRequests.AnyAsync(r => r.VaultId == vault.VaultId)));
    }

    [Fact]
    public async Task Monitor_DoesNotBackfillOwnersWithoutAnActiveVault()
    {
        var (owner, _) = await SeedAndLoginAsync("Owner", "novault", RoleNames.Owner);

        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>().ProcessDueAsync();
        }

        Assert.False(await WithDbAsync(db => db.ProofOfLives.AnyAsync(p => p.UserId == owner.UserId)));
    }
}
