using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Integrations.VnPay;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.Integration.Admin;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Payments;

/// <summary>Admin plans, payments, subscriptions and the VNPay check, plus the Owner return-URL allowlist, on a real host and database.</summary>
public sealed class AdminBillingIntegrationTests : AdminIntegrationTestBase
{
    private const string HashSecret = "admin-billing-test-secret-0123456789";
    private const string TmnCode = "ABCDEFGH";
    private const int FreePlanId = 1;
    private const int PremiumPlanId = 2;
    private const string ReturnA = "http://localhost:50808/payment/vnpay-return";
    private const string ReturnB = "https://digital-vault-psi.vercel.app/payment/vnpay-return";

    protected override IDictionary<string, string?>? ExtraConfigOverrides => new Dictionary<string, string?>
    {
        ["VnPay:TmnCode"] = TmnCode,
        ["VnPay:HashSecret"] = HashSecret,
    };

    private Task<(User User, string Token)> NewOwnerAsync(string name = "Bill Owner", string prefix = "billowner")
        => SeedAndLoginAsync(name, prefix, RoleNames.Owner);

    private static object NewPlan(string name = "Gold", decimal price = 199000m, int days = 30, int vaults = 20, long bytes = 5_000_000_000L, bool isActive = true)
        => new { name, price, durationDays = days, maxVaults = vaults, maxStorageBytes = bytes, isActive };

    private async Task<(long TransactionId, Dictionary<string, string> Query)> CreatePaymentAsync(string token, object? body = null)
    {
        var response = await PostJsonAsync("/api/v1/payments/vnpay", body ?? new { planId = PremiumPlanId }, token);
        await AssertStatusAsync(response, HttpStatusCode.OK);
        var json = await JsonAsync(response);
        var parsed = HttpUtility.ParseQueryString(new Uri(json.GetProperty("paymentUrl").GetString()!).Query);
        return (json.GetProperty("transactionId").GetInt64(), parsed.AllKeys.ToDictionary(k => k!, k => parsed[k]!, StringComparer.Ordinal));
    }

    private static string SignedResult(string txnRef, long amountVnd, string responseCode, string transactionStatus, string no = "14123456")
        => VnPaySigner.BuildQuery(new Dictionary<string, string>
        {
            ["vnp_TmnCode"] = TmnCode,
            ["vnp_Amount"] = (amountVnd * 100).ToString(CultureInfo.InvariantCulture),
            ["vnp_TxnRef"] = txnRef,
            ["vnp_TransactionNo"] = no,
            ["vnp_ResponseCode"] = responseCode,
            ["vnp_TransactionStatus"] = transactionStatus,
            ["vnp_BankCode"] = "NCB",
        }, HashSecret);

    private static async Task<JsonElement> OkJsonAsync(HttpResponseMessage response)
    {
        await AssertStatusAsync(response, HttpStatusCode.OK);
        return await JsonAsync(response);
    }

    // ---- Authorization

    [Fact]
    public async Task Given_NonAdmin_When_CallingAdminBillingEndpoints_Then_ForbiddenOrUnauthorized()
    {
        var (_, owner) = await NewOwnerAsync();
        var paths = new[]
        {
            (HttpMethod.Get, $"{Base}/subscription-plans"), (HttpMethod.Get, $"{Base}/payments"), (HttpMethod.Get, $"{Base}/payments/1"),
            (HttpMethod.Get, $"{Base}/subscriptions"), (HttpMethod.Get, $"{Base}/subscriptions/1"),
            (HttpMethod.Get, $"{Base}/integrations/vnpay"), (HttpMethod.Post, $"{Base}/integrations/vnpay/check"),
            (HttpMethod.Post, $"{Base}/subscription-plans"), (HttpMethod.Post, $"{Base}/subscription-plans/2/deactivate"),
            (HttpMethod.Post, $"{Base}/subscriptions/1/grant"), (HttpMethod.Post, $"{Base}/subscriptions/1/extend"),
            (HttpMethod.Post, $"{Base}/subscriptions/1/cancel"),
        };

        foreach (var (method, path) in paths)
        {
            using var asOwner = new HttpRequestMessage(method, path);
            asOwner.Headers.Authorization = new("Bearer", owner);
            if (method == HttpMethod.Post)
            {
                asOwner.Content = JsonContent.Create(new { });
            }

            Assert.Equal(HttpStatusCode.Forbidden, (await Client.SendAsync(asOwner)).StatusCode);

            using var anonymous = new HttpRequestMessage(method, path);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client.SendAsync(anonymous)).StatusCode);
        }
    }

    // ---- Plans

    [Fact]
    public async Task Given_Admin_When_CreatePlan_Then_Created_And_SeededIdentitySequenceDoesNotCollide()
    {
        var (_, admin) = await SeedAdminAsync();

        var response = await PostJsonAsync($"{Base}/subscription-plans", NewPlan(), admin);
        await AssertStatusAsync(response, HttpStatusCode.Created);
        var plan = await JsonAsync(response);

        Assert.True(plan.GetProperty("id").GetInt32() > PremiumPlanId);
        Assert.Equal("Gold", plan.GetProperty("name").GetString());
        Assert.Equal(199000m, plan.GetProperty("price").GetDecimal());
        Assert.False(plan.GetProperty("isFree").GetBoolean());
        Assert.True(plan.GetProperty("isActive").GetBoolean());
        Assert.Equal(0, plan.GetProperty("activeSubscribers").GetInt32());
        Assert.NotEqual(default, plan.GetProperty("createdAt").GetDateTime());
        Assert.NotEqual(default, plan.GetProperty("updatedAt").GetDateTime());

        var list = (await OkJsonAsync(await GetAsync($"{Base}/subscription-plans", admin))).EnumerateArray().ToList();
        Assert.Equal(["Free", "Premium", "Gold"], list.Select(p => p.GetProperty("name").GetString()).ToList());
        Assert.True(list[0].GetProperty("isFree").GetBoolean());
        var ownerPlans = await JsonAsync(await GetAsync("/api/v1/subscription-plans", admin));
        Assert.Equal(3, ownerPlans.GetArrayLength());
        Assert.Single(await AuditsAsync("Admin.PlanCreated"));
    }

    [Fact]
    public async Task Given_ExistingPlans_When_CreateInvalidPlans_Then_RejectedWithCodes()
    {
        var (_, admin) = await SeedAdminAsync();

        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan(name: "premium"), admin), 409, "PLAN_NAME_DUPLICATE");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan(name: " FREE ", price: 0), admin), 409, "PLAN_NAME_DUPLICATE");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan(name: "Another Free", price: 0, days: 0), admin), 409, "FREE_PLAN_ALREADY_EXISTS");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan(price: -1), admin), "price");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan(days: 0), admin), "durationDays");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan(vaults: 0), admin), "maxVaults");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan(bytes: 0), admin), "maxStorageBytes");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan(name: ""), admin), "name");

        Assert.Equal(2, await WithDbAsync(db => db.SubscriptionPlans.CountAsync()));
    }

    [Fact]
    public async Task Given_Plans_When_Update_Then_PaidChangesAndFreePlanIsProtected()
    {
        var (_, admin) = await SeedAdminAsync();
        var (_, ownerToken) = await NewOwnerAsync();

        var updated = await OkJsonAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}",
            new { name = "Premium Plus", price = 150000m, durationDays = 60, maxVaults = 15, maxStorageBytes = 3_000_000_000L }, admin));
        Assert.Equal("Premium Plus", updated.GetProperty("name").GetString());
        Assert.Equal(150000m, updated.GetProperty("price").GetDecimal());
        Assert.Equal(60, updated.GetProperty("durationDays").GetInt32());
        Assert.Contains("price: 99000 -> 150000", (await AuditsAsync("Admin.PlanUpdated")).Single().Details);

        // The free plan: rename and new limits apply to Owners without a subscription, but it cannot become paid.
        var free = await OkJsonAsync(await PutJsonAsync($"{Base}/subscription-plans/{FreePlanId}",
            new { name = "Starter", price = 0m, durationDays = 0, maxVaults = 2, maxStorageBytes = 60_000_000L }, admin));
        Assert.True(free.GetProperty("isFree").GetBoolean());
        var mine = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", ownerToken));
        Assert.Equal("Starter", mine.GetProperty("planName").GetString());
        Assert.Equal(2, mine.GetProperty("maxVaults").GetInt32());
        Assert.Equal(60_000_000L, mine.GetProperty("maxStorageBytes").GetInt64());

        await AssertProblemAsync(await PutJsonAsync($"{Base}/subscription-plans/{FreePlanId}",
            new { name = "Starter", price = 1000m, durationDays = 30, maxVaults = 2, maxStorageBytes = 60_000_000L }, admin), 422, "FREE_PLAN_PROTECTED");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscription-plans/{FreePlanId}/deactivate", null, admin), 422, "FREE_PLAN_PROTECTED");
        await AssertProblemAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}",
            new { name = "starter", price = 99000m, durationDays = 30, maxVaults = 10, maxStorageBytes = 1000L }, admin), 409, "PLAN_NAME_DUPLICATE");
        await AssertProblemAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}",
            new { name = "Premium Plus", price = 0m, durationDays = 0, maxVaults = 10, maxStorageBytes = 1000L }, admin), 409, "FREE_PLAN_ALREADY_EXISTS");
        await AssertProblemAsync(await PutJsonAsync($"{Base}/subscription-plans/999",
            new { name = "x", price = 1m, durationDays = 1, maxVaults = 1, maxStorageBytes = 1L }, admin), 404, "NOT_FOUND");
    }

    [Fact]
    public async Task Given_PaidPlan_When_Deactivated_Then_HiddenFromOwnersAndNotPurchasable_AndActivateRestores()
    {
        var (_, admin) = await SeedAdminAsync();
        var (_, owner) = await NewOwnerAsync();

        var off = await OkJsonAsync(await PostJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}/deactivate", null, admin));
        Assert.False(off.GetProperty("isActive").GetBoolean());

        var ownerPlans = await JsonAsync(await GetAsync("/api/v1/subscription-plans", owner));
        Assert.Equal(["Free"], ownerPlans.EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList());
        var adminPlans = await JsonAsync(await GetAsync($"{Base}/subscription-plans", admin));
        Assert.Equal(2, adminPlans.GetArrayLength()); // the Admin still sees it
        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId }, owner), 422, "PLAN_NOT_PURCHASABLE");

        var on = await OkJsonAsync(await PostJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}/activate", null, admin));
        Assert.True(on.GetProperty("isActive").GetBoolean());
        Assert.Equal(2, (await JsonAsync(await GetAsync("/api/v1/subscription-plans", owner))).GetArrayLength());
        await CreatePaymentAsync(owner);

        Assert.Single(await AuditsAsync("Admin.PlanDeactivated"));
        Assert.Single(await AuditsAsync("Admin.PlanActivated"));
        // Activating an already active plan changes nothing and writes nothing.
        await OkJsonAsync(await PostJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}/activate", null, admin));
        Assert.Single(await AuditsAsync("Admin.PlanActivated"));
    }

    // ---- Subscriptions

    [Fact]
    public async Task Given_Owner_When_GrantExtendCancel_Then_EffectivePlanLimitsAndAuditFollow()
    {
        var (adminUser, admin) = await SeedAdminAsync();
        var (owner, ownerToken) = await NewOwnerAsync();
        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "First" }, ownerToken)).StatusCode);
        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "Second" }, ownerToken), 422, "PLAN_VAULT_LIMIT_REACHED");

        var granted = await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/grant",
            new { planId = PremiumPlanId, reason = "Compensation for outage" }, admin));
        Assert.Equal("Premium", granted.GetProperty("current").GetProperty("planName").GetString());
        Assert.False(granted.GetProperty("current").GetProperty("isFree").GetBoolean());
        Assert.Equal(10, granted.GetProperty("current").GetProperty("maxVaults").GetInt32());
        Assert.Equal(1, granted.GetProperty("current").GetProperty("usage").GetProperty("vaultCount").GetInt32());
        var history = granted.GetProperty("history").EnumerateArray().ToList();
        Assert.Single(history);
        Assert.Equal("AdminGrant", history[0].GetProperty("source").GetString());
        Assert.Equal("Active", history[0].GetProperty("status").GetString());

        var mine = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", ownerToken));
        Assert.Equal("Premium", mine.GetProperty("planName").GetString());
        Assert.Equal(Time.GetUtcNow().UtcDateTime.AddDays(30), mine.GetProperty("endDate").GetDateTime().ToUniversalTime());
        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "Second" }, ownerToken)).StatusCode);

        // Granting the same plan again stacks onto the end date (same rule as a second purchase).
        await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/grant",
            new { planId = PremiumPlanId, durationDays = 10, reason = "Bonus" }, admin));
        var stacked = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", ownerToken));
        Assert.Equal(Time.GetUtcNow().UtcDateTime.AddDays(40), stacked.GetProperty("endDate").GetDateTime().ToUniversalTime());

        var extended = await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend",
            new { days = 5, reason = "Goodwill" }, admin));
        Assert.Equal(Time.GetUtcNow().UtcDateTime.AddDays(45), extended.GetProperty("current").GetProperty("endDate").GetDateTime().ToUniversalTime());

        var detail = await OkJsonAsync(await GetAsync($"{Base}/subscriptions/{owner.UserId}", admin));
        Assert.Equal(owner.Email, detail.GetProperty("userEmail").GetString());
        Assert.Equal(2, detail.GetProperty("current").GetProperty("usage").GetProperty("vaultCount").GetInt32());

        var cancelled = await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/cancel", new { reason = "Chargeback" }, admin));
        Assert.True(cancelled.GetProperty("current").GetProperty("isFree").GetBoolean());
        Assert.Equal("Cancelled", cancelled.GetProperty("history")[0].GetProperty("status").GetString());
        var backToFree = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", ownerToken));
        Assert.Equal("Free", backToFree.GetProperty("planName").GetString());
        // Data over the limit is kept and visible; only creating a new vault is blocked.
        Assert.Equal(2, (await JsonAsync(await GetAsync("/api/v1/vaults", ownerToken))).GetProperty("totalCount").GetInt32());
        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "Third" }, ownerToken), 422, "PLAN_VAULT_LIMIT_REACHED");

        // Audit rows (same transaction) carry the actor and the reason.
        var grants = await AuditsAsync("Admin.SubscriptionGranted");
        Assert.Equal(2, grants.Count);
        Assert.All(grants, g =>
        {
            Assert.Equal(adminUser.UserId, g.UserId);
            Assert.Equal("UserSubscription", g.EntityType);
            Assert.NotNull(g.EntityId);
        });
        Assert.Contains("Compensation for outage", grants[0].Details);
        Assert.Contains("Goodwill", (await AuditsAsync("Admin.SubscriptionExtended")).Single().Details);
        Assert.Contains("Chargeback", (await AuditsAsync("Admin.SubscriptionCancelled")).Single().Details);
    }

    [Fact]
    public async Task Given_AdminGrant_When_ReadingAuditLogs_Then_EntityNameAndDetailsShown_AndOwnerFeedDoesNotLeak()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, ownerToken) = await NewOwnerAsync("Grant Owner", "grantowner");
        var (other, _) = await NewOwnerAsync("Other Grantee", "othergrantee");
        await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/grant",
            new { planId = PremiumPlanId, reason = "Compensation for outage" }, admin));
        await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{other.UserId}/grant",
            new { planId = PremiumPlanId, reason = "Other reason" }, admin));
        var createdResponse = await PostJsonAsync($"{Base}/subscription-plans", NewPlan("Platinum"), admin);
        await AssertStatusAsync(createdResponse, HttpStatusCode.Created);
        var created = await JsonAsync(createdResponse);
        var newPlanId = created.GetProperty("id").GetInt32();

        var grants = await JsonAsync(await GetAsync($"{Base}/audit-logs?action=Admin.SubscriptionGranted&pageSize=50", admin));
        var items = grants.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        var ownerSubId = await WithDbAsync(db => db.UserSubscriptions.Where(s => s.UserId == owner.UserId).Select(s => s.SubscriptionId).SingleAsync());
        var otherSubId = await WithDbAsync(db => db.UserSubscriptions.Where(s => s.UserId == other.UserId).Select(s => s.SubscriptionId).SingleAsync());
        var ownerEntry = items.Single(i => i.GetProperty("entityId").GetInt32() == ownerSubId);
        Assert.Equal($"Premium - {owner.Email}", ownerEntry.GetProperty("entityName").GetString());
        Assert.Contains("Compensation for outage", ownerEntry.GetProperty("details").GetString());

        var planLogs = await JsonAsync(await GetAsync($"{Base}/audit-logs?entityType=SubscriptionPlan&entityId={newPlanId}", admin));
        Assert.Equal("Platinum", planLogs.GetProperty("items")[0].GetProperty("entityName").GetString());

        // Owner feed: own subscription shows only the plan name; another user's subscription resolves to nothing; no details field.
        var now = Time.GetUtcNow().UtcDateTime;
        await WithDbAsync(async db =>
        {
            foreach (var id in new[] { ownerSubId, otherSubId })
            {
                db.AuditLogs.Add(new AuditLog { UserId = owner.UserId, Action = "Test.Action", EntityType = "UserSubscription", EntityId = id, Result = AuditResults.Success, Timestamp = now, Details = "secret-details" });
            }

            db.AuditLogs.Add(new AuditLog { UserId = owner.UserId, Action = "Test.Action", EntityType = "SubscriptionPlan", EntityId = PremiumPlanId, Result = AuditResults.Success, Timestamp = now });
            await db.SaveChangesAsync();
        });
        var feedResponse = await GetAsync("/api/v1/me/activity?page=1&pageSize=50", ownerToken);
        var raw = await feedResponse.Content.ReadAsStringAsync();
        var feed = JsonDocument.Parse(raw).RootElement.GetProperty("items").EnumerateArray().ToList();
        string? NameOf(string type, int id) => feed
            .Where(i => i.GetProperty("entityType").GetString() == type && i.GetProperty("entityId").GetInt32() == id)
            .Select(i => i.GetProperty("entityName").GetString()).Single();
        Assert.Equal("Premium", NameOf("UserSubscription", ownerSubId));
        Assert.Null(NameOf("UserSubscription", otherSubId));
        Assert.Equal("Premium", NameOf("SubscriptionPlan", PremiumPlanId));
        Assert.DoesNotContain(other.Email, raw);
        Assert.DoesNotContain("secret-details", raw);
        Assert.DoesNotContain("details", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Given_InvalidSubscriptionActions_When_Called_Then_RejectedWithoutChanges()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        var (beneficiary, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);
        var url = $"{Base}/subscriptions/{owner.UserId}";

        await AssertProblemAsync(await PostJsonAsync($"{url}/extend", new { days = 5, reason = "x" }, admin), 422, "SUBSCRIPTION_NOT_ACTIVE");
        await AssertProblemAsync(await PostJsonAsync($"{url}/cancel", new { reason = "x" }, admin), 422, "SUBSCRIPTION_NOT_ACTIVE");
        await AssertProblemAsync(await PostJsonAsync($"{url}/grant", new { planId = FreePlanId, reason = "x" }, admin), 422, "FREE_PLAN_NOT_GRANTABLE");
        await AssertProblemAsync(await PostJsonAsync($"{url}/grant", new { planId = 999, reason = "x" }, admin), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscriptions/999999/grant", new { planId = PremiumPlanId, reason = "x" }, admin), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscriptions/{beneficiary.UserId}/grant", new { planId = PremiumPlanId, reason = "x" }, admin), 422, "TARGET_NOT_OWNER");
        await AssertProblemAsync(await GetAsync($"{Base}/subscriptions/{beneficiary.UserId}", admin), 422, "TARGET_NOT_OWNER");
        await AssertValidationAsync(await PostJsonAsync($"{url}/grant", new { planId = PremiumPlanId, reason = "" }, admin), "reason");
        await AssertValidationAsync(await PostJsonAsync($"{url}/grant", new { planId = PremiumPlanId, reason = new string('r', 501) }, admin), "reason");
        await AssertValidationAsync(await PostJsonAsync($"{url}/grant", new { planId = PremiumPlanId, durationDays = 0, reason = "x" }, admin), "durationDays");
        await AssertValidationAsync(await PostJsonAsync($"{url}/extend", new { days = 0, reason = "x" }, admin), "days");
        await AssertValidationAsync(await PostJsonAsync($"{url}/extend", new { days = 3651, reason = "x" }, admin), "days");
        await AssertValidationAsync(await PostJsonAsync($"{url}/cancel", new { reason = "  " }, admin), "reason");

        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync()));
        Assert.Equal(0, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action.StartsWith("Admin.Subscription"))));
    }

    [Fact]
    public async Task Given_Subscriptions_When_List_Then_FiltersAndEffectiveStatusWork()
    {
        var (_, admin) = await SeedAdminAsync();
        var (a, _) = await NewOwnerAsync("Alice Active", "alice");
        var (b, _) = await NewOwnerAsync("Bob Expired", "bob");
        var now = Time.GetUtcNow().UtcDateTime;
        await WithDbAsync(async db =>
        {
            db.UserSubscriptions.Add(new UserSubscription { UserId = a.UserId, PlanId = PremiumPlanId, StartDate = now.AddDays(-1), EndDate = now.AddDays(5), Status = UserSubscriptionStatus.Active, Source = SubscriptionSource.Payment });
            db.UserSubscriptions.Add(new UserSubscription { UserId = b.UserId, PlanId = PremiumPlanId, StartDate = now.AddDays(-40), EndDate = now.AddDays(-10), Status = UserSubscriptionStatus.Active, Source = SubscriptionSource.AdminGrant });
            await db.SaveChangesAsync();
        });

        var all = (await OkJsonAsync(await GetAsync($"{Base}/subscriptions", admin))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, all.Count);
        var bobRow = all.Single(i => i.GetProperty("userId").GetInt32() == b.UserId);
        Assert.Equal("Expired", bobRow.GetProperty("status").GetString()); // Active past its end date reads as Expired
        Assert.Equal("AdminGrant", bobRow.GetProperty("source").GetString());
        Assert.Equal("Premium", bobRow.GetProperty("planName").GetString());

        async Task<List<int>> UserIdsAsync(string query)
            => (await OkJsonAsync(await GetAsync($"{Base}/subscriptions?{query}", admin))).GetProperty("items").EnumerateArray()
                .Select(i => i.GetProperty("userId").GetInt32()).ToList();

        Assert.Equal([a.UserId], await UserIdsAsync("status=Active"));
        Assert.Equal([b.UserId], await UserIdsAsync("status=Expired"));
        Assert.Empty(await UserIdsAsync("status=Cancelled"));
        Assert.Equal([b.UserId], await UserIdsAsync("search=bob"));
        Assert.Equal(2, (await UserIdsAsync($"planId={PremiumPlanId}")).Count);
        Assert.Empty(await UserIdsAsync($"planId={FreePlanId}"));
        Assert.Equal(2, (await UserIdsAsync($"from={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}")).Count);
        Assert.Empty(await UserIdsAsync($"to={Uri.EscapeDataString(now.AddDays(-1).ToString("O"))}"));
        await AssertValidationAsync(await GetAsync($"{Base}/subscriptions?status=Bogus", admin), "status");
        await AssertValidationAsync(await GetAsync($"{Base}/subscriptions?pageSize=0", admin), "pageSize");

        var plans = (await JsonAsync(await GetAsync($"{Base}/subscription-plans", admin))).EnumerateArray().ToList();
        Assert.Equal(1, plans.Single(p => p.GetProperty("id").GetInt32() == PremiumPlanId).GetProperty("activeSubscribers").GetInt32());
    }

    // ---- Payments

    [Fact]
    public async Task Given_Payments_When_ListAndGet_Then_FiltersDetailAndFailureReason()
    {
        var (_, admin) = await SeedAdminAsync();
        var (buyer, buyerToken) = await NewOwnerAsync("Nguyen Buyer", "buyer");
        var (other, otherToken) = await NewOwnerAsync("Other Person", "other");

        var ok = await CreatePaymentAsync(buyerToken);
        Time.Advance(TimeSpan.FromMinutes(1));
        var failed = await CreatePaymentAsync(otherToken);
        Time.Advance(TimeSpan.FromMinutes(1));
        var pending = await CreatePaymentAsync(buyerToken);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"/api/v1/payments/vnpay/ipn?{SignedResult(ok.Query["vnp_TxnRef"], 99000, "00", "00", "11111111")}")).StatusCode);
        // The failed one is confirmed through the browser return of its payer.
        await AssertStatusAsync(await GetAsync($"/api/v1/payments/vnpay/return?{SignedResult(failed.Query["vnp_TxnRef"], 99000, "24", "02", "22222222")}", otherToken), HttpStatusCode.OK);

        var list = await OkJsonAsync(await GetAsync($"{Base}/payments", admin));
        Assert.Equal(3, list.GetProperty("totalCount").GetInt32());
        Assert.Equal(
            [pending.TransactionId, failed.TransactionId, ok.TransactionId],
            list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("transactionId").GetInt64()).ToList());

        async Task<List<long>> IdsAsync(string query)
            => (await OkJsonAsync(await GetAsync($"{Base}/payments?{query}", admin))).GetProperty("items").EnumerateArray()
                .Select(i => i.GetProperty("transactionId").GetInt64()).ToList();

        Assert.Equal([ok.TransactionId], await IdsAsync("status=Success"));
        Assert.Equal([failed.TransactionId], await IdsAsync("status=failed"));
        Assert.Equal([pending.TransactionId], await IdsAsync("status=Pending"));
        Assert.Equal([pending.TransactionId, ok.TransactionId], await IdsAsync($"userId={buyer.UserId}"));
        Assert.Equal([failed.TransactionId], await IdsAsync($"userId={other.UserId}&planId={PremiumPlanId}"));
        Assert.Empty(await IdsAsync($"planId={FreePlanId}"));
        Assert.Equal([failed.TransactionId], await IdsAsync("search=other%20person"));
        Assert.Equal([pending.TransactionId, ok.TransactionId], await IdsAsync($"search={Uri.EscapeDataString(buyer.Email[..8])}"));
        Assert.Equal([ok.TransactionId], await IdsAsync($"transactionCode={ok.Query["vnp_TxnRef"]}"));
        Assert.Equal([failed.TransactionId], await IdsAsync("transactionCode=22222222"));
        var now = Time.GetUtcNow().UtcDateTime;
        Assert.Equal(3, (await IdsAsync($"from={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}")).Count);
        Assert.Empty(await IdsAsync($"to={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}"));
        await AssertValidationAsync(await GetAsync($"{Base}/payments?status=Nope", admin), "status");
        await AssertValidationAsync(await GetAsync($"{Base}/payments?page=0", admin), "page");

        var detail = await OkJsonAsync(await GetAsync($"{Base}/payments/{failed.TransactionId}", admin));
        Assert.Equal(other.UserId, detail.GetProperty("userId").GetInt32());
        Assert.Equal(other.Email, detail.GetProperty("userEmail").GetString());
        Assert.Equal("Other Person", detail.GetProperty("userFullName").GetString());
        Assert.Equal("Premium", detail.GetProperty("planName").GetString());
        Assert.Equal(99000m, detail.GetProperty("amount").GetDecimal());
        Assert.Equal("Failed", detail.GetProperty("status").GetString());
        Assert.Equal(failed.Query["vnp_TxnRef"], detail.GetProperty("txnRef").GetString());
        Assert.Equal("22222222", detail.GetProperty("vnpTransactionNo").GetString());
        Assert.Equal("NCB", detail.GetProperty("bankCode").GetString());
        Assert.Equal("24", detail.GetProperty("responseCode").GetString());
        Assert.Equal("02", detail.GetProperty("transactionStatus").GetString());
        Assert.Equal(VnPayResponseCodes.Describe("24"), detail.GetProperty("failureReason").GetString());
        Assert.Equal("Return", detail.GetProperty("confirmedBy").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("paidAt").ValueKind);

        var success = await OkJsonAsync(await GetAsync($"{Base}/payments/{ok.TransactionId}", admin));
        Assert.Equal("Ipn", success.GetProperty("confirmedBy").GetString());
        Assert.Equal(JsonValueKind.Null, success.GetProperty("failureReason").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, success.GetProperty("paidAt").ValueKind);
        var pend = await OkJsonAsync(await GetAsync($"{Base}/payments/{pending.TransactionId}", admin));
        Assert.Equal(JsonValueKind.Null, pend.GetProperty("confirmedBy").ValueKind);

        await AssertProblemAsync(await GetAsync($"{Base}/payments/999999", admin), 404, "NOT_FOUND");

        // The Owner's own list also shows the failure reason and bank code.
        var mine = (await OkJsonAsync(await GetAsync("/api/v1/payments", otherToken))).GetProperty("items")[0];
        Assert.Equal(VnPayResponseCodes.Describe("24"), mine.GetProperty("failureReason").GetString());
        Assert.Equal("NCB", mine.GetProperty("bankCode").GetString());
    }

    [Fact]
    public void ResponseCodes_AllStandardCodesHaveVietnameseMeaning()
    {
        foreach (var code in new[] { "07", "09", "10", "11", "12", "13", "24", "51", "65", "75", "79", "99" })
        {
            Assert.Contains(code, VnPayResponseCodes.All.Keys);
            Assert.NotEqual(VnPayResponseCodes.Describe("zz"), VnPayResponseCodes.Describe(code));
        }
    }

    // ---- VNPay check

    [Fact]
    public async Task Given_ConfiguredVnPay_When_StatusAndCheck_Then_OkAndSecretNeverReturned()
    {
        var (_, admin) = await SeedAdminAsync();

        var statusRaw = await (await GetAsync($"{Base}/integrations/vnpay", admin)).Content.ReadAsStringAsync();
        var status = JsonDocument.Parse(statusRaw).RootElement;
        Assert.True(status.GetProperty("configured").GetBoolean());
        Assert.Equal("AB****GH", status.GetProperty("tmnCodeMasked").GetString());

        var checkResponse = await PostJsonAsync($"{Base}/integrations/vnpay/check", null, admin);
        var raw = await checkResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, checkResponse.StatusCode);
        var check = JsonDocument.Parse(raw).RootElement;
        Assert.True(check.GetProperty("ok").GetBoolean());
        Assert.Equal("AB****GH", check.GetProperty("tmnCodeMasked").GetString());
        Assert.All(check.GetProperty("checks").EnumerateArray(), c => Assert.True(c.GetProperty("ok").GetBoolean()));
        Assert.Contains("SignatureRoundTrip", check.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("note").GetString()));
        Assert.NotEqual(default, check.GetProperty("checkedAt").GetDateTime());

        foreach (var body in new[] { statusRaw, raw })
        {
            Assert.DoesNotContain(HashSecret, body);
            Assert.DoesNotContain(HashSecret[..6], body);
            Assert.DoesNotContain(TmnCode, body);
        }

        var audit = (await AuditsAsync("Admin.VnPayChecked")).Single();
        Assert.Equal("Success", audit.Result);
        Assert.DoesNotContain(HashSecret, audit.Details ?? string.Empty);
    }

    // ---- Return URL allowlist

    [Fact]
    public async Task Given_ReturnUrl_When_CreatePayment_Then_AllowlistedAcceptedAndOthersRejected()
    {
        var (_, owner) = await NewOwnerAsync();

        var withoutUrl = await CreatePaymentAsync(owner);
        Assert.Equal(ReturnA, withoutUrl.Query["vnp_ReturnUrl"]);

        var vercel = await CreatePaymentAsync(owner, new { planId = PremiumPlanId, returnUrl = ReturnB });
        Assert.Equal(ReturnB, vercel.Query["vnp_ReturnUrl"]);
        Assert.True(VnPaySigner.Verify(vercel.Query, HashSecret));

        var normalized = await CreatePaymentAsync(owner, new { planId = PremiumPlanId, returnUrl = "  HTTPS://Digital-Vault-PSI.vercel.app/payment/vnpay-return/ " });
        Assert.Equal(ReturnB, normalized.Query["vnp_ReturnUrl"]);

        var before = await WithDbAsync(db => db.PaymentTransactions.CountAsync());
        foreach (var bad in new[]
                 {
                     "https://evil.example.com/payment/vnpay-return",
                     "https://digital-vault-psi.vercel.app/payment/vnpay-return?x=1",
                     "https://digital-vault-psi.vercel.app.evil.com/payment/vnpay-return",
                     "javascript:alert(1)",
                     "/payment/vnpay-return",
                     "https://digital-vault-psi.vercel.app/payment/vnpay-return#frag",
                 })
        {
            await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId, returnUrl = bad }, owner), 400, "INVALID_RETURN_URL");
        }

        Assert.Equal(before, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));

        // The result verification does not depend on which return URL was used.
        var result = await GetAsync($"/api/v1/payments/vnpay/return?{SignedResult(vercel.Query["vnp_TxnRef"], 99000, "00", "00")}", owner);
        await AssertStatusAsync(result, HttpStatusCode.OK);
        Assert.Equal("Success", (await JsonAsync(result)).GetProperty("status").GetString());
    }
}

/// <summary>The VNPay check on a host where the hash secret is not configured.</summary>
public sealed class AdminVnPayMissingSecretTests : AdminIntegrationTestBase
{
    protected override IDictionary<string, string?>? ExtraConfigOverrides => new Dictionary<string, string?>
    {
        ["VnPay:TmnCode"] = "ABCDEFGH",
        ["VnPay:HashSecret"] = string.Empty,
    };

    [Fact]
    public async Task Given_MissingSecret_When_StatusAndCheck_Then_NotOkAndReportsMissingItem()
    {
        var (_, admin) = await SeedAdminAsync();

        var status = await JsonAsync(await GetAsync($"{Base}/integrations/vnpay", admin));
        Assert.False(status.GetProperty("configured").GetBoolean());
        Assert.Equal(["HashSecret"], status.GetProperty("missingItems").EnumerateArray().Select(i => i.GetString()).ToList());

        var response = await PostJsonAsync($"{Base}/integrations/vnpay/check", null, admin);
        await AssertStatusAsync(response, HttpStatusCode.OK);
        var json = await JsonAsync(response);
        Assert.False(json.GetProperty("ok").GetBoolean());
        var failedNames = json.GetProperty("checks").EnumerateArray().Where(c => !c.GetProperty("ok").GetBoolean()).Select(c => c.GetProperty("name").GetString()).ToList();
        Assert.Contains("HashSecret", failedNames);
        Assert.Contains("SignatureRoundTrip", failedNames);
        Assert.Equal("Failure", (await AuditsAsync("Admin.VnPayChecked")).Single().Result);
    }
}
