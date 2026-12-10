using System.Net;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.Tests.Integration.Handover;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Payments;

/// <summary>GET /owner/vaults/{id}/access-log: entityName is resolved in batch, scoped to the vault's owner.</summary>
public sealed class VaultAccessLogEntityNameIntegrationTests : HandoverIntegrationTestBase
{
    private async Task AddAuditAsync(int actorId, string entityType, int entityId)
    {
        var now = Time.GetUtcNow().UtcDateTime;
        await WithDbAsync(async db =>
        {
            db.AuditLogs.Add(new AuditLog
            {
                UserId = actorId,
                Action = "Test.Action",
                EntityType = entityType,
                EntityId = entityId,
                Result = AuditResults.Success,
                Timestamp = now,
            });
            await db.SaveChangesAsync();
        });
    }

    private static List<JsonElement> RowsOf(JsonElement body, string type, int id)
        => body.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("entityType").GetString() == type && i.GetProperty("entityId").GetInt32() == id)
            .ToList();

    [Fact]
    public async Task Given_OwnVault_When_GetAccessLog_Then_NamesForVaultAndAssetRows_AndNothingForeign()
    {
        var (owner, token) = await SeedAndLoginAsync("Log Owner", "logowner", RoleNames.Owner);
        var (other, otherToken) = await SeedAndLoginAsync("Log Other", "logother", RoleNames.Owner);
        var ownVault = await SeedVaultAsync(owner.UserId, "My Logged Vault", []);
        var foreignVault = await SeedVaultAsync(other.UserId, "Secret Foreign Vault", []);
        var ownAssetId = await WithDbAsync(db => db.DigitalAssets.Where(a => a.VaultId == ownVault.VaultId).Select(a => a.AssetId).SingleAsync());
        var foreignAssetId = await WithDbAsync(db => db.DigitalAssets.Where(a => a.VaultId == foreignVault.VaultId).Select(a => a.AssetId).SingleAsync());

        await AddAuditAsync(owner.UserId, "Vault", ownVault.VaultId);
        await AddAuditAsync(owner.UserId, "Asset", ownAssetId);
        await AddAuditAsync(owner.UserId, "Vault", foreignVault.VaultId);
        await AddAuditAsync(owner.UserId, "Asset", foreignAssetId);
        await AddAuditAsync(owner.UserId, "HandoverCase", ownVault.VaultId);

        var response = await GetAsync($"/api/v1/owner/vaults/{ownVault.VaultId}/access-log?page=1&pageSize=50", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var body = JsonDocument.Parse(raw).RootElement;

        var vaultRow = Assert.Single(RowsOf(body, "Vault", ownVault.VaultId));
        Assert.Equal("My Logged Vault", vaultRow.GetProperty("entityName").GetString());
        var assetRow = Assert.Single(RowsOf(body, "Asset", ownAssetId));
        Assert.Equal("Primary Crypto Wallet", assetRow.GetProperty("entityName").GetString());

        // Foreign vault/asset ids are not part of this vault's log at all, and the unsupported type never gets a name.
        Assert.Empty(RowsOf(body, "Vault", foreignVault.VaultId));
        Assert.Empty(RowsOf(body, "Asset", foreignAssetId));
        Assert.DoesNotContain(body.GetProperty("items").EnumerateArray(), i => i.GetProperty("entityType").GetString() == "HandoverCase");
        Assert.DoesNotContain("Secret Foreign Vault", raw);
        Assert.False(body.GetProperty("items")[0].TryGetProperty("details", out _));

        // Another owner cannot read the log (unchanged 404).
        await AssertProblemAsync(await GetAsync($"/api/v1/owner/vaults/{ownVault.VaultId}/access-log", otherToken), 404, "NOT_FOUND");
    }
}
