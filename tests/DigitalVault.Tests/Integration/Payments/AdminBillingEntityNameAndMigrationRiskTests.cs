using System.Net;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.Integration.Admin;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace DigitalVault.Tests.Integration.Payments;

/// <summary>entityName in GET /me/activity (scoped to the caller) and GET /admin/audit-logs (unscoped).</summary>
public sealed class EntityNameScopeRiskTests : AdminIntegrationTestBase
{
    private const int PremiumPlanId = 2;

    private Task AddAuditAsync(int actorId, string? type, int? id, string? details = null)
    {
        var now = Time.GetUtcNow().UtcDateTime;
        return WithDbAsync(async db =>
        {
            db.AuditLogs.Add(new AuditLog { UserId = actorId, Action = "Test.Action", EntityType = type, EntityId = id, Result = AuditResults.Success, Timestamp = now, Details = details });
            await db.SaveChangesAsync();
        });
    }

    private static string? NameOf(JsonElement body, string type, int id)
    {
        var names = body.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("entityType").GetString() == type && i.GetProperty("entityId") is { ValueKind: JsonValueKind.Number } e && e.GetInt32() == id)
            .Select(i => i.GetProperty("entityName") is { ValueKind: not JsonValueKind.Null } n ? n.GetString() : null)
            .Distinct().ToList();
        return Assert.Single(names);
    }

    [Fact]
    public async Task Given_ForeignHandoverAndBillingEntities_When_OwnerFeed_Then_EveryNameIsNullAndNothingLeaks()
    {
        var (adminUser, admin) = await SeedAdminAsync();
        await SeedAndLoginAsync("Legal One", "legal1", RoleNames.LegalVerifier);
        var victim = await OpenDraftCaseAsync(); // owner "Owner", vault "Admin Case Vault", executor "Exec One", beneficiary "Ben"
        await SubmitForLegalAsync(victim);
        var (mallory, malloryToken) = await SeedAndLoginAsync("Mallory", "mallory", RoleNames.Owner);

        var ids = await WithDbAsync(async db => new
        {
            Asset = await db.DigitalAssets.Where(a => a.VaultId == victim.Vault.VaultId).Select(a => a.AssetId).SingleAsync(),
            Allocation = await db.BeneficiaryAssignments.Select(b => b.AssignmentId).FirstAsync(),
            HandoverDocument = await db.HandoverDocuments.Select(h => h.HandoverDocumentId).FirstAsync(),
            Verification = await db.LegalVerifications.Select(v => v.VerificationId).FirstAsync(),
        });
        var sub = await WithDbAsync(async db =>
        {
            var s = new UserSubscription { UserId = victim.Owner.UserId, PlanId = PremiumPlanId, StartDate = Time.GetUtcNow().UtcDateTime, EndDate = Time.GetUtcNow().UtcDateTime.AddDays(5), Status = UserSubscriptionStatus.Active, Source = SubscriptionSource.AdminGrant };
            db.UserSubscriptions.Add(s);
            var pay = new PaymentTransaction { UserId = victim.Owner.UserId, PlanId = PremiumPlanId, Amount = 99000m, PaymentMethod = "VNPay", TransactionCode = "TX-VICTIM", Status = PaymentStatus.Pending };
            db.PaymentTransactions.Add(pay);
            await db.SaveChangesAsync();
            return (s.SubscriptionId, (int)pay.TransactionId);
        });

        var refs = new (string Type, int Id)[]
        {
            ("Vault", victim.Vault.VaultId), ("Asset", ids.Asset), ("BeneficiaryAssignment", ids.Allocation),
            ("ExecutorAssignment", victim.AssignmentId), ("HandoverRequest", victim.CaseId),
            ("User", victim.Owner.UserId), ("User", victim.Executor.UserId), ("User", victim.Beneficiary.UserId),
            ("UserSubscription", sub.SubscriptionId), ("PaymentTransaction", sub.Item2),
            ("HandoverDocument", ids.HandoverDocument), ("LegalVerification", ids.Verification),
        };
        foreach (var (type, id) in refs)
        {
            await AddAuditAsync(mallory.UserId, type, id, details: "internal-details-" + type);
        }

        var response = await GetAsync("/api/v1/me/activity?page=1&pageSize=100", malloryToken);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(raw).RootElement;
        foreach (var (type, id) in refs)
        {
            Assert.Null(NameOf(body, type, id));
        }

        foreach (var secret in new[] { "Admin Case Vault", "Exec One", victim.Owner.Email, victim.Executor.Email, victim.Beneficiary.Email, "Primary Crypto Wallet", "TX-VICTIM", "internal-details" })
        {
            Assert.DoesNotContain(secret, raw);
        }

        // The admin sees every one of them resolved (except types without a name).
        foreach (var (type, id) in refs)
        {
            await AddAuditAsync(adminUser.UserId, type, id);
        }

        var adminBody = await JsonAsync(await GetAsync($"{Base}/audit-logs?action=Test.Action&pageSize=100", admin));
        var adminItems = adminBody.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("actorUserId").GetInt32() == adminUser.UserId).ToList();
        string? AdminName(string type, int id) => adminItems.Single(i => i.GetProperty("entityType").GetString() == type && i.GetProperty("entityId").GetInt32() == id)
            .GetProperty("entityName") is { ValueKind: not JsonValueKind.Null } n ? n.GetString() : null;
        Assert.Equal("Admin Case Vault", AdminName("Vault", victim.Vault.VaultId));
        Assert.Equal("Primary Crypto Wallet", AdminName("Asset", ids.Asset));
        Assert.Equal("Admin Case Vault (Exec One)", AdminName("ExecutorAssignment", victim.AssignmentId));
        Assert.Contains("Admin Case Vault", AdminName("HandoverRequest", victim.CaseId));
        Assert.Contains("Primary Crypto Wallet", AdminName("BeneficiaryAssignment", ids.Allocation));
        Assert.Equal("Owner", AdminName("User", victim.Owner.UserId));
        Assert.Contains(victim.Owner.Email, AdminName("UserSubscription", sub.SubscriptionId));
        Assert.StartsWith("Premium - ", AdminName("UserSubscription", sub.SubscriptionId));
        Assert.Equal("VNPay - Premium", AdminName("PaymentTransaction", sub.Item2));
        Assert.NotNull(AdminName("HandoverDocument", ids.HandoverDocument));
        Assert.NotNull(AdminName("LegalVerification", ids.Verification));
    }

    [Fact]
    public async Task Given_OwnAndForeignRows_When_OwnerFeed_Then_OwnerOnlySeesOwnNamesAndAdminOnlyTypesStayNullEvenForOwn()
    {
        var own = await OpenDraftCaseAsync();
        var (other, otherToken) = await SeedAndLoginAsync("Other Owner", "otherowner", RoleNames.Owner);
        var otherVault = await SeedVaultAsync(other.UserId, "Other Vault", []);
        var token = await LoginTokenAsync(own.Owner.Email);
        var allocationId = await WithDbAsync(db => db.BeneficiaryAssignments.Select(b => b.AssignmentId).FirstAsync());

        await AddAuditAsync(own.Owner.UserId, "Vault", own.Vault.VaultId);
        await AddAuditAsync(own.Owner.UserId, "Vault", otherVault.VaultId);
        await AddAuditAsync(own.Owner.UserId, "ExecutorAssignment", own.AssignmentId);
        await AddAuditAsync(own.Owner.UserId, "HandoverRequest", own.CaseId);
        await AddAuditAsync(own.Owner.UserId, "BeneficiaryAssignment", allocationId);
        await AddAuditAsync(own.Owner.UserId, "LegalVerification", 1);
        await AddAuditAsync(own.Owner.UserId, "HandoverCase", 1);
        await AddAuditAsync(own.Owner.UserId, "DigitalSignature", 1);
        await AddAuditAsync(own.Owner.UserId, "Vault", 123456789); // deleted / never existed
        await AddAuditAsync(own.Owner.UserId, "Vault", null);
        await AddAuditAsync(own.Owner.UserId, null, 5);
        await AddAuditAsync(own.Owner.UserId, "", 5);
        await AddAuditAsync(own.Owner.UserId, "vault", own.Vault.VaultId); // type is case-sensitive: unknown

        var body = await JsonAsync(await GetAsync("/api/v1/me/activity?page=1&pageSize=100", token));

        Assert.Equal("Admin Case Vault", NameOf(body, "Vault", own.Vault.VaultId));
        Assert.Null(NameOf(body, "Vault", otherVault.VaultId));
        Assert.Null(NameOf(body, "Vault", 123456789));
        Assert.Equal("Admin Case Vault (Exec One)", NameOf(body, "ExecutorAssignment", own.AssignmentId));
        Assert.Contains("Admin Case Vault", NameOf(body, "HandoverRequest", own.CaseId));
        Assert.Contains("Primary Crypto Wallet", NameOf(body, "BeneficiaryAssignment", allocationId));
        Assert.Null(NameOf(body, "LegalVerification", 1));
        Assert.Null(NameOf(body, "HandoverCase", 1));
        Assert.Null(NameOf(body, "DigitalSignature", 1));
        Assert.Null(NameOf(body, "vault", own.Vault.VaultId));
        Assert.DoesNotContain("Other Vault", body.GetRawText());
        Assert.Equal(0, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.UserId == other.UserId && a.Action == "Test.Action")));

        // The other owner's feed does not contain the first owner's rows at all.
        var otherRaw = await (await GetAsync("/api/v1/me/activity?page=1&pageSize=100", otherToken)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Admin Case Vault", otherRaw);
        Assert.DoesNotContain("Test.Action", otherRaw);
    }

    [Fact]
    public async Task Given_AdminAndOwnerFeeds_When_ManyRows_Then_NamesResolvedWithoutErrorsAtPageEdges()
    {
        var (adminUser, admin) = await SeedAdminAsync();
        var (owner, token) = await SeedAndLoginAsync("Edge Owner", "edge", RoleNames.Owner);
        var vault = await SeedVaultAsync(owner.UserId, "Edge Vault", []);
        for (var i = 0; i < 30; i++)
        {
            await AddAuditAsync(owner.UserId, "Vault", vault.VaultId);
        }

        var page = await JsonAsync(await GetAsync("/api/v1/me/activity?page=1&pageSize=100", token));
        Assert.Equal("Edge Vault", NameOf(page, "Vault", vault.VaultId));
        var empty = await JsonAsync(await GetAsync("/api/v1/me/activity?page=100000&pageSize=100", token));
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync("/api/v1/me/activity?page=100001", token)).StatusCode);

        var adminEmpty = await GetAsync($"{Base}/audit-logs?page=100000&pageSize=100", admin);
        Assert.Equal(HttpStatusCode.OK, adminEmpty.StatusCode);
        Assert.NotNull(adminUser);
    }

    [Fact]
    public async Task Given_AdminBillingAudit_When_OwnerReadsFeed_Then_AdminActionsOnTheirSubscriptionAreNotExposedAsDetails()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, token) = await SeedAndLoginAsync("Billing Owner", "billing", RoleNames.Owner);
        await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/grant", new { planId = PremiumPlanId, reason = "Internal note: VIP customer" }, admin);

        var raw = await (await GetAsync("/api/v1/me/activity?page=1&pageSize=100", token)).Content.ReadAsStringAsync();

        // Audit rows are written with the Admin as actor, so they are not part of the Owner's own feed at all.
        Assert.DoesNotContain("Internal note", raw);
        Assert.DoesNotContain("Admin.SubscriptionGranted", raw);
    }
}

/// <summary>AdminBilling migration: backfills, Down conversion of Cancelled rows, re-applying, and the identity-sequence fix.</summary>
public sealed class AdminBillingMigrationRiskTests : IAsyncLifetime
{
    private const string Previous = "20261208170514_AddVnPaySubscriptions";
    private readonly string _database = $"dv_migrisk_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    private AppDbContext CreateContext() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);

    public async Task InitializeAsync() => _connectionString = await TestInfrastructure.PostgresContainer.ConnectionStringForAsync(_database);

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var ctx = CreateContext();
        await ctx.Database.EnsureDeletedAsync();
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task ExecAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private Task<long> ColumnCountAsync(string table, string column)
        => ScalarAsync<long>($"select count(*) from information_schema.columns where table_name='{table}' and column_name='{column}'");

    [Fact]
    public async Task Given_DataBeforeAndAfter_When_DownThenUp_Then_CancelledBecomesExpiredBackfillsAndSequenceWorks()
    {
        await using (var ctx = CreateContext())
        {
            await ctx.Database.MigrateAsync();
            var user = new User { FullName = "Mig", Email = "mig@example.test", Status = UserStatus.Active, SecurityStamp = Guid.NewGuid(), Authentication = new Authentication { PasswordHash = "x" } };
            ctx.Users.Add(user);
            await ctx.SaveChangesAsync();
            var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            ctx.UserSubscriptions.Add(new UserSubscription { UserId = user.UserId, PlanId = 2, StartDate = start, EndDate = start.AddDays(30), Status = UserSubscriptionStatus.Cancelled, Source = SubscriptionSource.AdminGrant });
            ctx.UserSubscriptions.Add(new UserSubscription { UserId = user.UserId, PlanId = 2, StartDate = start.AddDays(40), EndDate = start.AddDays(70), Status = UserSubscriptionStatus.Active, Source = SubscriptionSource.Payment });
            await ctx.SaveChangesAsync();
            ctx.AuditLogs.Add(new AuditLog { UserId = user.UserId, Action = "Test.Action", Result = AuditResults.Success, Timestamp = start, Details = "some details" });
            await ctx.SaveChangesAsync();
        }

        // Down: new columns are gone, a Cancelled row degrades to Expired, and the old CHECK rejects Cancelled again.
        await using (var ctx = CreateContext())
        {
            await ctx.GetService<IMigrator>().MigrateAsync(Previous);
        }

        foreach (var (table, column) in new[]
                 {
                     ("USER_SUBSCRIPTIONS", "Source"), ("USER_SUBSCRIPTIONS", "CreatedAt"), ("SUBSCRIPTION_PLANS", "UpdatedAt"),
                     ("PAYMENT_TRANSACTIONS", "BankCode"), ("PAYMENT_TRANSACTIONS", "ConfirmedBy"), ("PAYMENT_TRANSACTIONS", "ProviderTransactionStatus"),
                     ("AUDIT_LOGS", "Details"),
                 })
        {
            Assert.True(0 == await ColumnCountAsync(table, column), $"{table}.{column} must be dropped by Down");
        }

        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from \"USER_SUBSCRIPTIONS\" where \"Status\"='Expired'"));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from \"USER_SUBSCRIPTIONS\" where \"Status\"='Cancelled'"));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync("update \"USER_SUBSCRIPTIONS\" set \"Status\"='Cancelled'"));
        Assert.Equal("23514", ex.SqlState);

        // Up again: backfill and defaults on the pre-existing rows.
        await using (var ctx = CreateContext())
        {
            await ctx.Database.MigrateAsync();
            Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
            Assert.False(ctx.Database.HasPendingModelChanges());

            var subs = await ctx.UserSubscriptions.AsNoTracking().OrderBy(s => s.SubscriptionId).ToListAsync();
            Assert.Equal(2, subs.Count);
            Assert.All(subs, s => Assert.Equal(s.StartDate, s.CreatedAt)); // CreatedAt backfilled from StartDate, not 0001-01-01
            Assert.All(subs, s => Assert.Equal(SubscriptionSource.Payment, s.Source)); // default
            Assert.Equal(UserSubscriptionStatus.Expired, subs[0].Status);

            var plans = await ctx.SubscriptionPlans.AsNoTracking().OrderBy(p => p.PlanId).ToListAsync();
            Assert.All(plans, p => Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), p.UpdatedAt));

            // The sequence was advanced past the explicitly seeded ids, and Cancelled is accepted again.
            var plan = new SubscriptionPlan { PlanName = "AfterUp", MaxVaults = 1, MaxStorageBytes = 1, Price = 1m, DurationDays = 1, IsActive = true };
            ctx.SubscriptionPlans.Add(plan);
            subs[1].Status = UserSubscriptionStatus.Cancelled;
            ctx.UserSubscriptions.Attach(subs[1]);
            ctx.Entry(subs[1]).Property(s => s.Status).IsModified = true;
            await ctx.SaveChangesAsync();
            Assert.Equal(3, plan.PlanId);
            Assert.Equal(1L, await ScalarAsync<long>("select count(*) from \"USER_SUBSCRIPTIONS\" where \"Status\"='Cancelled'"));
            var bad = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync("update \"USER_SUBSCRIPTIONS\" set \"Source\"='Bogus'"));
            Assert.Equal("23514", bad.SqlState);
        }
    }

    [Fact]
    public async Task Given_FullyMigratedDatabase_When_DownToInitialAndBack_Then_RoundTripSucceeds()
    {
        await using (var ctx = CreateContext())
        {
            await ctx.Database.MigrateAsync();
        }

        await using (var ctx = CreateContext())
        {
            await ctx.GetService<IMigrator>().MigrateAsync(Previous);
            Assert.Equal(7, (await ctx.Database.GetAppliedMigrationsAsync()).Count());
        }

        await using (var ctx = CreateContext())
        {
            await ctx.Database.MigrateAsync();
            Assert.Equal(8, (await ctx.Database.GetAppliedMigrationsAsync()).Count());
            Assert.Equal(2, await ctx.SubscriptionPlans.CountAsync());
        }
    }
}
