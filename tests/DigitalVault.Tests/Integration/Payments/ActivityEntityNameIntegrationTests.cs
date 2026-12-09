using System.Net;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.Integration.Handover;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Payments;

/// <summary>GET /me/activity: entityName is resolved in batch, only for entities the caller owns.</summary>
public sealed class ActivityEntityNameIntegrationTests : HandoverIntegrationTestBase
{
    private const int PremiumPlanId = 2;

    private async Task<long> SeedPaymentAsync(int userId, string code)
        => await WithDbAsync(async db =>
        {
            var p = new PaymentTransaction
            {
                UserId = userId,
                PlanId = PremiumPlanId,
                Amount = 99000m,
                PaymentMethod = "VNPay",
                TransactionCode = code,
                Status = PaymentStatus.Pending,
            };
            db.PaymentTransactions.Add(p);
            await db.SaveChangesAsync();
            return p.TransactionId;
        });

    private async Task AddAuditAsync(int actorId, string? entityType, int? entityId)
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

    /// <summary>The entityName shared by every item of that type/id (login etc. also write rows, so there may be several).</summary>
    private static string? NameOf(JsonElement body, string type, int id)
    {
        var names = body.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("entityType").GetString() == type && i.GetProperty("entityId").GetInt32() == id)
            .Select(i => i.GetProperty("entityName") is { ValueKind: not JsonValueKind.Null } n ? n.GetString() : null)
            .Distinct()
            .ToList();
        return Assert.Single(names);
    }

    [Fact]
    public async Task Given_OwnAndForeignEntities_When_GetMyActivity_Then_EntityNameOnlyForOwnOrNull()
    {
        var (owner, token) = await SeedAndLoginAsync("Activity Owner", "actowner", RoleNames.Owner);
        var (other, _) = await SeedAndLoginAsync("Other Owner", "actother", RoleNames.Owner);
        var ownVault = await SeedVaultAsync(owner.UserId, "My Own Vault", []);
        var foreignVault = await SeedVaultAsync(other.UserId, "Secret Foreign Vault", []);
        var ownAssetId = await WithDbAsync(db => db.DigitalAssets.Where(a => a.VaultId == ownVault.VaultId).Select(a => a.AssetId).SingleAsync());
        var foreignAssetId = await WithDbAsync(db => db.DigitalAssets.Where(a => a.VaultId == foreignVault.VaultId).Select(a => a.AssetId).SingleAsync());
        var ownPayment = (int)await SeedPaymentAsync(owner.UserId, "TX-OWN-1");
        var foreignPayment = (int)await SeedPaymentAsync(other.UserId, "TX-OTHER-1");

        await AddAuditAsync(owner.UserId, "Vault", ownVault.VaultId);
        await AddAuditAsync(owner.UserId, "Vault", foreignVault.VaultId);
        await AddAuditAsync(owner.UserId, "Vault", 987654);
        await AddAuditAsync(owner.UserId, "Asset", ownAssetId);
        await AddAuditAsync(owner.UserId, "Asset", foreignAssetId);
        await AddAuditAsync(owner.UserId, "PaymentTransaction", ownPayment);
        await AddAuditAsync(owner.UserId, "PaymentTransaction", foreignPayment);
        await AddAuditAsync(owner.UserId, "User", owner.UserId);
        await AddAuditAsync(owner.UserId, "User", other.UserId);
        await AddAuditAsync(owner.UserId, "HandoverCase", 1);
        await AddAuditAsync(owner.UserId, "SomethingUnknown", 5);
        await AddAuditAsync(owner.UserId, null, null);

        var response = await GetAsync("/api/v1/me/activity?page=1&pageSize=50", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);

        Assert.Equal("My Own Vault", NameOf(body, "Vault", ownVault.VaultId));
        Assert.Null(NameOf(body, "Vault", foreignVault.VaultId));
        Assert.Null(NameOf(body, "Vault", 987654));
        Assert.Equal("Primary Crypto Wallet", NameOf(body, "Asset", ownAssetId));
        Assert.Null(NameOf(body, "Asset", foreignAssetId));
        Assert.Equal("VNPay - Premium", NameOf(body, "PaymentTransaction", ownPayment));
        Assert.Null(NameOf(body, "PaymentTransaction", foreignPayment));
        Assert.Equal("Activity Owner", NameOf(body, "User", owner.UserId));
        Assert.Null(NameOf(body, "User", other.UserId));
        Assert.Null(NameOf(body, "HandoverCase", 1));
        Assert.Null(NameOf(body, "SomethingUnknown", 5));
        Assert.DoesNotContain("Secret Foreign Vault", await response.Content.ReadAsStringAsync());
    }
}
