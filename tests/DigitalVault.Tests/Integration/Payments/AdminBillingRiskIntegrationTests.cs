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

/// <summary>Shared helpers for the risk-focused Admin billing tests (real host, isolated PostgreSQL database, injected clock).</summary>
public abstract class BillingRiskTestBase : AdminIntegrationTestBase
{
    protected const string HashSecret = "risk-billing-secret-9876543210-xyz";
    protected const string TmnCode = "RISKTMN1";
    protected const int FreePlanId = 1;
    protected const int PremiumPlanId = 2;
    protected const string ReturnA = "http://localhost:50808/payment/vnpay-return";
    protected const string ReturnB = "https://digital-vault-psi.vercel.app/payment/vnpay-return";

    protected override IDictionary<string, string?>? ExtraConfigOverrides => new Dictionary<string, string?>
    {
        ["VnPay:TmnCode"] = TmnCode,
        ["VnPay:HashSecret"] = HashSecret,
    };

    protected DateTime Now => Time.GetUtcNow().UtcDateTime;

    protected Task<(User User, string Token)> NewOwnerAsync(string name = "Risk Owner", string prefix = "riskowner")
        => SeedAndLoginAsync(name, prefix, RoleNames.Owner);

    protected static object NewPlan(string name = "Gold", decimal price = 199000m, int days = 15, int vaults = 20, long bytes = 5_000_000_000L, bool isActive = true)
        => new { name, price, durationDays = days, maxVaults = vaults, maxStorageBytes = bytes, isActive };

    protected static object PlanBody(string name, decimal price, int days, int vaults, long bytes)
        => new { name, price, durationDays = days, maxVaults = vaults, maxStorageBytes = bytes };

    protected static async Task<JsonElement> OkJsonAsync(HttpResponseMessage response)
    {
        await AssertStatusAsync(response, HttpStatusCode.OK);
        return await JsonAsync(response);
    }

    protected async Task<int> CreatePlanAsync(string adminToken, object body)
    {
        var response = await PostJsonAsync($"{Base}/subscription-plans", body, adminToken);
        await AssertStatusAsync(response, HttpStatusCode.Created);
        return (await JsonAsync(response)).GetProperty("id").GetInt32();
    }

    protected Task<HttpResponseMessage> GrantAsync(string adminToken, int userId, int planId, int? days = null, string reason = "risk grant")
        => PostJsonAsync($"{Base}/subscriptions/{userId}/grant",
            days is null ? new { planId, reason } : (object)new { planId, durationDays = days, reason }, adminToken);

    protected async Task<(long TransactionId, string TxnRef, decimal Amount)> CreatePaymentAsync(string token, int planId = PremiumPlanId, string? returnUrl = null)
    {
        var response = await PostJsonAsync("/api/v1/payments/vnpay", returnUrl is null ? new { planId } : (object)new { planId, returnUrl }, token);
        await AssertStatusAsync(response, HttpStatusCode.OK);
        var json = await JsonAsync(response);
        var query = HttpUtility.ParseQueryString(new Uri(json.GetProperty("paymentUrl").GetString()!).Query);
        return (json.GetProperty("transactionId").GetInt64(), query["vnp_TxnRef"]!, json.GetProperty("amount").GetDecimal());
    }

    protected static string Signed(string txnRef, decimal amountVnd, string? responseCode = "00", string transactionStatus = "00", string no = "14123456")
    {
        var p = new Dictionary<string, string>
        {
            ["vnp_TmnCode"] = TmnCode,
            ["vnp_Amount"] = ((long)(amountVnd * 100)).ToString(CultureInfo.InvariantCulture),
            ["vnp_TxnRef"] = txnRef,
            ["vnp_TransactionNo"] = no,
            ["vnp_TransactionStatus"] = transactionStatus,
            ["vnp_BankCode"] = "NCB",
        };
        if (responseCode is not null)
        {
            p["vnp_ResponseCode"] = responseCode;
        }

        return VnPaySigner.BuildQuery(p, HashSecret);
    }

    protected async Task<string> IpnAsync(string query)
    {
        var response = await GetAsync($"/api/v1/payments/vnpay/ipn?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>Pays for a plan end to end through the IPN and returns the payment.</summary>
    protected async Task BuyAsync(string ownerToken, int planId = PremiumPlanId)
    {
        var p = await CreatePaymentAsync(ownerToken, planId);
        var reply = await IpnAsync(Signed(p.TxnRef, p.Amount));
        Assert.Contains("\"00\"", reply);
    }

    protected Task<int> AdminAuditCountAsync() => WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action.StartsWith("Admin.")));

    protected Task<int> SeedSubscriptionAsync(int userId, int planId, TimeSpan startOffset, TimeSpan endOffset, UserSubscriptionStatus status = UserSubscriptionStatus.Active)
        => WithDbAsync(async db =>
        {
            var s = new UserSubscription
            {
                UserId = userId,
                PlanId = planId,
                StartDate = Now + startOffset,
                EndDate = Now + endOffset,
                Status = status,
                Source = SubscriptionSource.Payment,
            };
            db.UserSubscriptions.Add(s);
            await db.SaveChangesAsync();
            return s.SubscriptionId;
        });
}

/// <summary>Authorization, target resolution (404/422) and audit atomicity for Admin billing writes.</summary>
public sealed class AdminBillingAuthorizationRiskTests : BillingRiskTestBase
{
    private static List<(HttpMethod Method, string Path, object? Body)> Endpoints(int victimId) =>
    [
        (HttpMethod.Get, $"{Base}/integrations/vnpay", null),
        (HttpMethod.Post, $"{Base}/integrations/vnpay/check", null),
        (HttpMethod.Get, $"{Base}/subscription-plans", null),
        (HttpMethod.Post, $"{Base}/subscription-plans", NewPlan("Intruder Plan")),
        (HttpMethod.Put, $"{Base}/subscription-plans/{PremiumPlanId}", PlanBody("Hacked", 1m, 1, 1, 1)),
        (HttpMethod.Post, $"{Base}/subscription-plans/{PremiumPlanId}/activate", null),
        (HttpMethod.Post, $"{Base}/subscription-plans/{PremiumPlanId}/deactivate", null),
        (HttpMethod.Get, $"{Base}/payments", null),
        (HttpMethod.Get, $"{Base}/payments/1", null),
        (HttpMethod.Get, $"{Base}/subscriptions", null),
        (HttpMethod.Get, $"{Base}/subscriptions/{victimId}", null),
        (HttpMethod.Post, $"{Base}/subscriptions/{victimId}/grant", new { planId = PremiumPlanId, reason = "x" }),
        (HttpMethod.Post, $"{Base}/subscriptions/{victimId}/extend", new { days = 5, reason = "x" }),
        (HttpMethod.Post, $"{Base}/subscriptions/{victimId}/cancel", new { reason = "x" }),
    ];

    private async Task<HttpStatusCode> SendAsync(HttpMethod method, string path, object? body, string? token)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        else if (method != HttpMethod.Get)
        {
            request.Content = JsonContent.Create(new { });
        }

        return (await Client.SendAsync(request)).StatusCode;
    }

    [Theory]
    [InlineData(RoleNames.Owner)]
    [InlineData(RoleNames.Executor)]
    [InlineData(RoleNames.LegalVerifier)]
    [InlineData(RoleNames.Beneficiary)]
    public async Task Given_NonAdminRole_When_CallingEveryAdminBillingEndpoint_Then_403AndNoStateChange(string role)
    {
        await SeedAdminAsync();
        var (victim, _) = await NewOwnerAsync("Victim", "victim");
        var (actor, token) = await SeedAndLoginAsync("Intruder", "intruder", role);
        var before = await AdminAuditCountAsync();

        foreach (var (method, path, body) in Endpoints(victim.UserId))
        {
            Assert.True(HttpStatusCode.Forbidden == await SendAsync(method, path, body, token), $"{method} {path} as {role} must be 403");
        }

        // The caller also cannot upgrade himself.
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(HttpMethod.Post, $"{Base}/subscriptions/{actor.UserId}/grant", new { planId = PremiumPlanId, reason = "self" }, token));

        Assert.Equal(2, await WithDbAsync(db => db.SubscriptionPlans.CountAsync()));
        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync()));
        Assert.Equal(before, await AdminAuditCountAsync());
        var premium = await WithDbAsync(db => db.SubscriptionPlans.AsNoTracking().SingleAsync(p => p.PlanId == PremiumPlanId));
        Assert.Equal("Premium", premium.PlanName);
        Assert.Equal(99000m, premium.Price);
        Assert.True(premium.IsActive);
    }

    [Fact]
    public async Task Given_NoValidToken_When_CallingEveryAdminBillingEndpoint_Then_401()
    {
        var (_, admin) = await SeedAdminAsync();
        var (victim, _) = await NewOwnerAsync("Victim", "victim");

        foreach (var (method, path, body) in Endpoints(victim.UserId))
        {
            Assert.True(HttpStatusCode.Unauthorized == await SendAsync(method, path, body, null), $"anonymous {method} {path}");
            Assert.True(HttpStatusCode.Unauthorized == await SendAsync(method, path, body, "not.a.jwt"), $"garbage token {method} {path}");
        }

        // A genuine admin token stops working once it expires (15 minutes).
        Assert.Equal(HttpStatusCode.OK, await SendAsync(HttpMethod.Get, $"{Base}/subscription-plans", null, admin));
        Time.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(31));
        foreach (var (method, path, body) in Endpoints(victim.UserId))
        {
            Assert.True(HttpStatusCode.Unauthorized == await SendAsync(method, path, body, admin), $"expired token {method} {path}");
        }

        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync()));
    }

    [Fact]
    public async Task Given_Admin_When_DeletingAPlan_Then_NoSuchEndpointAndPlanSurvives()
    {
        var (_, admin) = await SeedAdminAsync();

        var response = await DeleteAsync($"{Base}/subscription-plans/{PremiumPlanId}", admin);

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Equal(2, await WithDbAsync(db => db.SubscriptionPlans.CountAsync()));
    }

    [Fact]
    public async Task Given_UnknownOrNonOwnerTargets_When_ReadGrantExtendCancel_Then_404Or422AndNothingWritten()
    {
        var (adminUser, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        var (executor, _) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);
        var (verifier, _) = await SeedAndLoginAsync("Legal", "legal", RoleNames.LegalVerifier);
        var (beneficiary, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        foreach (var missing in new[] { 999_999, 0, -5 })
        {
            await AssertProblemAsync(await GetAsync($"{Base}/subscriptions/{missing}", admin), 404, "NOT_FOUND");
            await AssertProblemAsync(await GrantAsync(admin, missing, PremiumPlanId), 404, "NOT_FOUND");
            await AssertProblemAsync(await PostJsonAsync($"{Base}/subscriptions/{missing}/extend", new { days = 1, reason = "x" }, admin), 404, "NOT_FOUND");
            await AssertProblemAsync(await PostJsonAsync($"{Base}/subscriptions/{missing}/cancel", new { reason = "x" }, admin), 404, "NOT_FOUND");
        }

        foreach (var target in new[] { executor.UserId, verifier.UserId, beneficiary.UserId, adminUser.UserId })
        {
            await AssertProblemAsync(await GetAsync($"{Base}/subscriptions/{target}", admin), 422, "TARGET_NOT_OWNER");
            await AssertProblemAsync(await GrantAsync(admin, target, PremiumPlanId), 422, "TARGET_NOT_OWNER");
            await AssertProblemAsync(await PostJsonAsync($"{Base}/subscriptions/{target}/extend", new { days = 1, reason = "x" }, admin), 422, "TARGET_NOT_OWNER");
            await AssertProblemAsync(await PostJsonAsync($"{Base}/subscriptions/{target}/cancel", new { reason = "x" }, admin), 422, "TARGET_NOT_OWNER");
        }

        // Precedence: the target is resolved before the plan; the body shape is validated before both.
        await AssertProblemAsync(await GrantAsync(admin, 999_999, FreePlanId), 404, "NOT_FOUND");
        await AssertProblemAsync(await GrantAsync(admin, beneficiary.UserId, 999_999), 422, "TARGET_NOT_OWNER");
        await AssertProblemAsync(await GrantAsync(admin, owner.UserId, 999_999), 404, "NOT_FOUND");
        await AssertValidationAsync(await GrantAsync(admin, 999_999, PremiumPlanId, reason: ""), "reason");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscriptions/{beneficiary.UserId}/grant", new { planId = 0, reason = "x" }, admin), "planId");

        // A non-numeric id never reaches the service.
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"{Base}/subscriptions/abc", admin)).StatusCode);

        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync()));
        Assert.Equal(0, await AdminAuditCountAsync());
    }

    [Fact]
    public async Task Given_OwnerWithAdditionalRole_When_Granted_Then_Works()
    {
        var (_, admin) = await SeedAdminAsync();
        var (dual, token) = await SeedAndLoginAsync("Dual", "dual", RoleNames.Owner, RoleNames.Beneficiary);

        await OkJsonAsync(await GrantAsync(admin, dual.UserId, PremiumPlanId));

        Assert.Equal("Premium", (await OkJsonAsync(await GetAsync("/api/v1/me/subscription", token))).GetProperty("planName").GetString());
    }

    [Theory]
    [InlineData(UserStatus.Locked)]
    [InlineData(UserStatus.Disabled)]
    [InlineData(UserStatus.PendingVerification)]
    public async Task Given_NonActiveOwnerAccount_When_Grant_Then_NeverServerErrorAndAuditMatchesOutcome(UserStatus status)
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        await WithDbAsync(async db =>
        {
            var u = await db.Users.SingleAsync(x => x.UserId == owner.UserId);
            u.Status = status;
            await db.SaveChangesAsync();
        });

        var response = await GrantAsync(admin, owner.UserId, PremiumPlanId);

        Assert.True((int)response.StatusCode < 500, $"Got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var granted = response.StatusCode == HttpStatusCode.OK;
        Assert.Equal(granted ? 1 : 0, await WithDbAsync(db => db.UserSubscriptions.CountAsync(s => s.UserId == owner.UserId)));
        Assert.Equal(granted ? 1 : 0, (await AuditsAsync("Admin.SubscriptionGranted")).Count);
    }

    [Fact]
    public async Task Given_OwnerDeletedByAdmin_When_ReadAndGrant_Then_NeverServerError()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        var deleted = await DeleteAsync($"{Base}/users/{owner.UserId}", admin);
        Assert.True((int)deleted.StatusCode < 500);

        var read = await GetAsync($"{Base}/subscriptions/{owner.UserId}", admin);
        var grant = await GrantAsync(admin, owner.UserId, PremiumPlanId);
        var extend = await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend", new { days = 1, reason = "x" }, admin);
        var cancel = await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/cancel", new { reason = "x" }, admin);

        foreach (var r in new[] { read, grant, extend, cancel })
        {
            Assert.True((int)r.StatusCode < 500, $"Got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        }
    }

    [Fact]
    public async Task Given_ClientSuppliedActor_When_AdminWrites_Then_AuditUsesTokenIdentity()
    {
        var (adminUser, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        var (other, _) = await SeedAndLoginAsync("Someone Else", "someone", RoleNames.Admin);

        var response = await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/grant",
            new { planId = PremiumPlanId, reason = "actor spoof", userId = other.UserId, actorUserId = other.UserId, adminId = other.UserId, grantedBy = other.UserId }, admin);
        await AssertStatusAsync(response, HttpStatusCode.OK);

        var audit = (await AuditsAsync("Admin.SubscriptionGranted")).Single();
        Assert.Equal(adminUser.UserId, audit.UserId);
    }
}

/// <summary>Plan CRUD invariants: rules, price/limit semantics, uniqueness, concurrency and the identity-sequence fix.</summary>
public sealed class AdminBillingPlanRiskTests : BillingRiskTestBase
{
    [Fact]
    public async Task Given_PriceChanged_When_OldAndNewPaymentsFinalize_Then_PastAmountUnchangedAndNewPriceOnlyForNewPurchases()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, token) = await NewOwnerAsync();
        var old = await CreatePaymentAsync(token);
        Assert.Equal(99000m, old.Amount);

        await OkJsonAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}", PlanBody("Premium", 150000m, 30, 10, 2_147_483_648L), admin));
        var fresh = await CreatePaymentAsync(token);
        Assert.Equal(150000m, fresh.Amount);

        // The old order is still settled at the price it was created with; paying it at the new price is refused.
        Assert.Contains("\"04\"", await IpnAsync(Signed(fresh.TxnRef, 99000m)));
        Assert.Contains("\"00\"", await IpnAsync(Signed(old.TxnRef, 99000m)));
        Assert.Contains("\"00\"", await IpnAsync(Signed(fresh.TxnRef, 150000m)));

        Assert.Equal(99000m, (await OkJsonAsync(await GetAsync($"{Base}/payments/{old.TransactionId}", admin))).GetProperty("amount").GetDecimal());
        Assert.Equal(150000m, (await OkJsonAsync(await GetAsync($"{Base}/payments/{fresh.TransactionId}", admin))).GetProperty("amount").GetDecimal());
        var mine = (await OkJsonAsync(await GetAsync("/api/v1/payments", token))).GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("transactionId").GetInt64(), i => i.GetProperty("amount").GetDecimal());
        Assert.Equal(99000m, mine[old.TransactionId]);
        Assert.Equal(150000m, mine[fresh.TransactionId]);
        Assert.Equal(1, await WithDbAsync(db => db.UserSubscriptions.CountAsync(s => s.UserId == owner.UserId)));
    }

    [Fact]
    public async Task Given_SubscribedOwner_When_PlanLimitsChange_Then_AppliedImmediatelyAndDataKept()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, token) = await NewOwnerAsync();
        await OkJsonAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId));
        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "V1" }, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "V2" }, token)).StatusCode);

        await OkJsonAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}", PlanBody("Premium", 99000m, 30, 1, 1000L), admin));

        var mine = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", token));
        Assert.Equal(1, mine.GetProperty("maxVaults").GetInt32());
        Assert.Equal(1000L, mine.GetProperty("maxStorageBytes").GetInt64());
        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "V3" }, token), 422, "PLAN_VAULT_LIMIT_REACHED");
        Assert.Equal(2, (await JsonAsync(await GetAsync("/api/v1/vaults", token))).GetProperty("totalCount").GetInt32()); // over-limit data stays visible

        await OkJsonAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}", PlanBody("Premium", 99000m, 30, 3, 1000L), admin));
        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "V3" }, token)).StatusCode);
    }

    [Fact]
    public async Task Given_FreePlan_When_Edited_Then_StaysFreeActiveAndDurationIgnored()
    {
        var (_, admin) = await SeedAdminAsync();

        var kept = await OkJsonAsync(await PutJsonAsync($"{Base}/subscription-plans/{FreePlanId}", PlanBody("Basic", 0m, 30, 3, 100_000_000L), admin));
        Assert.True(kept.GetProperty("isFree").GetBoolean());
        Assert.Equal(0, kept.GetProperty("durationDays").GetInt32()); // the submitted 30 is ignored
        Assert.True(kept.GetProperty("isActive").GetBoolean());

        await AssertProblemAsync(await PutJsonAsync($"{Base}/subscription-plans/{FreePlanId}", PlanBody("Basic", 0.01m, 30, 3, 1L), admin), 422, "FREE_PLAN_PROTECTED");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscription-plans/{FreePlanId}/deactivate", null, admin), 422, "FREE_PLAN_PROTECTED");
        // Rejected attempts leave the plan untouched and write no audit.
        var free = await WithDbAsync(db => db.SubscriptionPlans.AsNoTracking().SingleAsync(p => p.PlanId == FreePlanId));
        Assert.Equal(0m, free.Price);
        Assert.True(free.IsActive);
        Assert.Equal("Basic", free.PlanName);
        Assert.Empty(await AuditsAsync("Admin.PlanDeactivated"));
        Assert.Single(await AuditsAsync("Admin.PlanUpdated"));

        // Free plan limits reach brand-new owners without any subscription.
        var (_, token) = await NewOwnerAsync("Fresh", "fresh");
        var mine = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", token));
        Assert.Equal("Basic", mine.GetProperty("planName").GetString());
        Assert.Equal(3, mine.GetProperty("maxVaults").GetInt32());
        Assert.True(mine.GetProperty("isFree").GetBoolean());
    }

    [Fact]
    public async Task Given_PlanShapeBoundaries_When_CreateOrUpdate_Then_ValidatedAtTheEdges()
    {
        var (_, admin) = await SeedAdminAsync();

        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("D1", days: 3651), admin), "durationDays");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("D2", days: -1), admin), "durationDays");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("P1", price: 100_000_000_001m), admin), "price");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("V1", vaults: 100_001), admin), "maxVaults");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("N1", bytes: -1), admin), "maxStorageBytes");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("   "), admin), "name");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan(new string('n', 101)), admin), "name");
        await AssertValidationAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}", PlanBody("Premium", 99000m, 3651, 10, 1L), admin), "durationDays");
        await AssertValidationAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}", PlanBody("Premium", 99000m, 0, 10, 1L), admin), "durationDays");
        Assert.Equal(2, await WithDbAsync(db => db.SubscriptionPlans.CountAsync()));
        Assert.Equal(0, await AdminAuditCountAsync());

        // The exact boundaries are accepted.
        var max = await PostJsonAsync($"{Base}/subscription-plans", NewPlan(new string('m', 100), price: 100_000_000_000m, days: 3650, vaults: 100_000, bytes: long.MaxValue), admin);
        await AssertStatusAsync(max, HttpStatusCode.Created);
        Assert.Equal(3650, (await JsonAsync(max)).GetProperty("durationDays").GetInt32());

        // A paid plan created inactive is hidden from Owners and cannot be bought until activated.
        var hiddenId = await CreatePlanAsync(admin, NewPlan("Hidden", isActive: false));
        var (_, token) = await NewOwnerAsync();
        var ownerPlans = await (await GetAsync("/api/v1/subscription-plans", token)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Hidden", ownerPlans);
        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = hiddenId }, token), 422, "PLAN_NOT_PURCHASABLE");
    }

    [Fact]
    public async Task Given_PlanNames_When_CaseWhitespaceAndUnicodeVary_Then_UniquenessIsCaseInsensitiveAndTrimmed()
    {
        var (_, admin) = await SeedAdminAsync();

        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("  PREMIUM  "), admin), 409, "PLAN_NAME_DUPLICATE");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("\tpremium\n"), admin), 409, "PLAN_NAME_DUPLICATE");
        var trimmedId = await CreatePlanAsync(admin, NewPlan("  Spaced Out  "));
        Assert.Equal("Spaced Out", (await WithDbAsync(db => db.SubscriptionPlans.AsNoTracking().SingleAsync(p => p.PlanId == trimmedId))).PlanName);
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("SPACED OUT"), admin), 409, "PLAN_NAME_DUPLICATE");
        // An inner space makes it a different name.
        await CreatePlanAsync(admin, NewPlan("Spac ed Out"));

        await CreatePlanAsync(admin, NewPlan("Đồng"));
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscription-plans", NewPlan("ĐỒNG"), admin), 409, "PLAN_NAME_DUPLICATE");

        // Renaming a plan to a different casing of its own name is fine; taking another plan's name is not.
        var renamed = await OkJsonAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}", PlanBody("  PREMIUM ", 99000m, 30, 10, 2_147_483_648L), admin));
        Assert.Equal("PREMIUM", renamed.GetProperty("name").GetString());
        await AssertProblemAsync(await PutJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}", PlanBody(" spaced out", 99000m, 30, 10, 1L), admin), 409, "PLAN_NAME_DUPLICATE");
        await AssertProblemAsync(await PutJsonAsync($"{Base}/subscription-plans/{trimmedId}", PlanBody("free", 5m, 5, 1, 1L), admin), 409, "PLAN_NAME_DUPLICATE");
    }

    [Fact]
    public async Task Given_SeededIdentitySequence_When_SecondPaidPlanCreatedAndPurchased_Then_EndToEndWorks()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, token) = await NewOwnerAsync();
        var goldId = await CreatePlanAsync(admin, NewPlan("Gold", price: 199000m, days: 15, vaults: 20, bytes: 5_000_000_000L));
        var silverId = await CreatePlanAsync(admin, NewPlan("Silver", price: 50000m, days: 7, vaults: 3));
        Assert.True(goldId > PremiumPlanId && silverId > goldId);

        var payment = await CreatePaymentAsync(token, goldId);
        Assert.Equal(199000m, payment.Amount);
        Assert.Contains("\"00\"", await IpnAsync(Signed(payment.TxnRef, 199000m)));

        var mine = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", token));
        Assert.Equal("Gold", mine.GetProperty("planName").GetString());
        Assert.Equal(20, mine.GetProperty("maxVaults").GetInt32());
        Assert.Equal(Now.AddDays(15), mine.GetProperty("endDate").GetDateTime().ToUniversalTime());
        var detail = await OkJsonAsync(await GetAsync($"{Base}/payments/{payment.TransactionId}", admin));
        Assert.Equal("Gold", detail.GetProperty("planName").GetString());
        Assert.Equal(goldId, detail.GetProperty("planId").GetInt32());

        // Buying a different plan replaces Gold: the old row reads Expired, never two Active rows.
        var silver = await CreatePaymentAsync(token, silverId);
        Assert.Contains("\"00\"", await IpnAsync(Signed(silver.TxnRef, 50000m)));
        var history = (await OkJsonAsync(await GetAsync($"{Base}/subscriptions/{owner.UserId}", admin))).GetProperty("history").EnumerateArray().ToList();
        Assert.Equal(["Active", "Expired"], history.Select(h => h.GetProperty("status").GetString()).ToList());
        Assert.Equal(["Silver", "Gold"], history.Select(h => h.GetProperty("planName").GetString()).ToList());
    }

    [Fact]
    public async Task Given_SameNameCreatedConcurrently_When_Racing_Then_OneWinsAndNoServerError()
    {
        var (_, admin) = await SeedAdminAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => PostJsonAsync($"{Base}/subscription-plans", NewPlan("Racer"), admin)));

        var codes = responses.Select(r => (int)r.StatusCode).ToList();
        Assert.True(codes.All(c => c < 500), $"Statuses: {string.Join(",", codes)}");
        Assert.Equal(1, codes.Count(c => c == 201));
        Assert.All(responses.Where(r => (int)r.StatusCode != 201), r => Assert.Equal(409, (int)r.StatusCode));
        Assert.Equal(1, await WithDbAsync(db => db.SubscriptionPlans.CountAsync(p => p.PlanName == "Racer")));
        Assert.Single(await AuditsAsync("Admin.PlanCreated"));
    }

    [Fact]
    public async Task Given_ConcurrentUpdatesAndToggles_When_Racing_Then_NoServerErrorAndAuditMatchesChanges()
    {
        var (_, admin) = await SeedAdminAsync();
        var goldId = await CreatePlanAsync(admin, NewPlan("Gold"));

        var updates = Enumerable.Range(1, 5).Select(i => PutJsonAsync($"{Base}/subscription-plans/{goldId}", PlanBody("Gold", 1000m * i, 10, 5, 1000L), admin));
        var toggles = Enumerable.Range(0, 4).Select(i => PostJsonAsync($"{Base}/subscription-plans/{goldId}/{(i % 2 == 0 ? "deactivate" : "activate")}", null, admin));
        var all = await Task.WhenAll(updates.Concat(toggles));

        Assert.All(all, r => Assert.True((int)r.StatusCode < 500, $"Got {(int)r.StatusCode}: {r.Content.ReadAsStringAsync().Result}"));
        // Only calls that succeeded may be audited: never more audit rows than successful writes.
        var succeeded = all.Count(r => r.StatusCode == HttpStatusCode.OK);
        var audits = (await AuditsAsync("Admin.PlanUpdated")).Count + (await AuditsAsync("Admin.PlanActivated")).Count + (await AuditsAsync("Admin.PlanDeactivated")).Count;
        Assert.True(audits <= succeeded && audits >= 1, $"audits={audits} succeeded={succeeded}");
    }

    [Fact]
    public async Task Given_PlansAndAccounts_When_ListingPlans_Then_ActiveSubscribersCountOnlyLiveOwners()
    {
        var (_, admin) = await SeedAdminAsync();
        var (a, _) = await NewOwnerAsync("A", "a");
        var (b, _) = await NewOwnerAsync("B", "b");
        var (c, _) = await NewOwnerAsync("C", "c");
        var (d, _) = await NewOwnerAsync("D", "d");
        await GrantAsync(admin, a.UserId, PremiumPlanId);
        await GrantAsync(admin, b.UserId, PremiumPlanId);
        await SeedSubscriptionAsync(d.UserId, PremiumPlanId, TimeSpan.FromDays(-40), TimeSpan.FromDays(-10)); // expired
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.UserId == c.UserId)).Status = UserStatus.Locked;
            await db.SaveChangesAsync();
        });
        await PostJsonAsync($"{Base}/subscriptions/{b.UserId}/cancel", new { reason = "gone" }, admin);

        var plans = (await OkJsonAsync(await GetAsync($"{Base}/subscription-plans", admin))).EnumerateArray()
            .ToDictionary(p => p.GetProperty("id").GetInt32(), p => p.GetProperty("activeSubscribers").GetInt32());

        Assert.Equal(1, plans[PremiumPlanId]); // only A
        Assert.Equal(2, plans[FreePlanId]); // B (cancelled) and D (expired); C is locked, A is paid
    }
}

/// <summary>Grant/extend/cancel semantics, effective status over time and the purchase-after-cancel path.</summary>
public sealed class AdminBillingSubscriptionRiskTests : BillingRiskTestBase
{
    [Fact]
    public async Task Given_PaidPlan_When_GrantDifferentPlan_Then_ReplacesAndSamePlanStacks()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, token) = await NewOwnerAsync();
        var goldId = await CreatePlanAsync(admin, NewPlan("Gold", days: 15, vaults: 20));
        await OkJsonAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId));

        var replaced = await OkJsonAsync(await GrantAsync(admin, owner.UserId, goldId));

        var current = replaced.GetProperty("current");
        Assert.Equal("Gold", current.GetProperty("planName").GetString());
        Assert.Equal(Now, current.GetProperty("startDate").GetDateTime().ToUniversalTime());
        Assert.Equal(Now.AddDays(15), current.GetProperty("endDate").GetDateTime().ToUniversalTime());
        Assert.Equal(20, current.GetProperty("maxVaults").GetInt32());
        var history = replaced.GetProperty("history").EnumerateArray().ToList();
        Assert.Equal(["Gold:Active", "Premium:Expired"], history.Select(h => $"{h.GetProperty("planName").GetString()}:{h.GetProperty("status").GetString()}").ToList());

        // Going back to Premium replaces Gold again and never revives the old Premium row.
        var back = await OkJsonAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId));
        Assert.Equal(3, back.GetProperty("history").GetArrayLength());
        Assert.Equal(1, back.GetProperty("history").EnumerateArray().Count(h => h.GetProperty("status").GetString() == "Active"));
        Assert.Equal(Now.AddDays(30), (await OkJsonAsync(await GetAsync("/api/v1/me/subscription", token))).GetProperty("endDate").GetDateTime().ToUniversalTime());
        Assert.Equal(0, (await OkJsonAsync(await GetAsync($"{Base}/subscription-plans", admin))).EnumerateArray()
            .Single(p => p.GetProperty("id").GetInt32() == goldId).GetProperty("activeSubscribers").GetInt32());
    }

    [Fact]
    public async Task Given_StoredActiveButPastDue_When_Grant_Then_StartsFreshAndOldRowReadsExpired()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        await SeedSubscriptionAsync(owner.UserId, PremiumPlanId, TimeSpan.FromDays(-40), TimeSpan.FromDays(-10));

        var result = await OkJsonAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId, days: 10));

        Assert.Equal(Now.AddDays(10), result.GetProperty("current").GetProperty("endDate").GetDateTime().ToUniversalTime()); // not -10 + 10
        var history = result.GetProperty("history").EnumerateArray().Select(h => h.GetProperty("status").GetString()).ToList();
        Assert.Equal(["Active", "Expired"], history);
    }

    [Fact]
    public async Task Given_NoLiveSubscription_When_ExtendOrCancel_Then_422AndNothingChanges()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        var expiredId = await SeedSubscriptionAsync(owner.UserId, PremiumPlanId, TimeSpan.FromDays(-40), TimeSpan.FromDays(-1));
        var url = $"{Base}/subscriptions/{owner.UserId}";

        await AssertProblemAsync(await PostJsonAsync($"{url}/extend", new { days = 5, reason = "x" }, admin), 422, "SUBSCRIPTION_NOT_ACTIVE");
        await AssertProblemAsync(await PostJsonAsync($"{url}/cancel", new { reason = "x" }, admin), 422, "SUBSCRIPTION_NOT_ACTIVE");

        var row = await WithDbAsync(db => db.UserSubscriptions.AsNoTracking().SingleAsync(s => s.SubscriptionId == expiredId));
        Assert.Equal(Now.AddDays(-1), row.EndDate);
        Assert.Equal(UserSubscriptionStatus.Active, row.Status); // an expired row is not touched (not flipped to Cancelled)

        // Replaced (Expired) and Cancelled rows cannot be extended either.
        await WithDbAsync(async db =>
        {
            (await db.UserSubscriptions.SingleAsync(s => s.SubscriptionId == expiredId)).EndDate = Now.AddDays(10);
            (await db.UserSubscriptions.SingleAsync(s => s.SubscriptionId == expiredId)).Status = UserSubscriptionStatus.Expired;
            await db.SaveChangesAsync();
        });
        await AssertProblemAsync(await PostJsonAsync($"{url}/extend", new { days = 5, reason = "x" }, admin), 422, "SUBSCRIPTION_NOT_ACTIVE");
        await OkJsonAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId));
        await OkJsonAsync(await PostJsonAsync($"{url}/cancel", new { reason = "x" }, admin));
        await AssertProblemAsync(await PostJsonAsync($"{url}/extend", new { days = 5, reason = "x" }, admin), 422, "SUBSCRIPTION_NOT_ACTIVE");
        await AssertProblemAsync(await PostJsonAsync($"{url}/cancel", new { reason = "again" }, admin), 422, "SUBSCRIPTION_NOT_ACTIVE");
        Assert.Single(await AuditsAsync("Admin.SubscriptionCancelled"));
        Assert.Empty(await AuditsAsync("Admin.SubscriptionExtended"));
    }

    [Fact]
    public async Task Given_ClockMovesPastEnd_When_Reading_Then_FreeLimitsAndExpiredStatusAndNoExtend()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, token) = await NewOwnerAsync();
        await OkJsonAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId, days: 1));
        await OkJsonAsync(await GetAsync("/api/v1/me/subscription", token));

        Time.Advance(TimeSpan.FromHours(25));
        var freshAdmin = await LoginTokenAsync((await WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Roles.Any(r => r.RoleName == RoleNames.Admin)))).Email);
        var freshOwner = await LoginTokenAsync(owner.Email);

        var mine = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", freshOwner));
        Assert.True(mine.GetProperty("isFree").GetBoolean());
        var row = (await OkJsonAsync(await GetAsync($"{Base}/subscriptions?status=Expired", freshAdmin))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal("Expired", row.GetProperty("status").GetString());
        Assert.Empty((await OkJsonAsync(await GetAsync($"{Base}/subscriptions?status=Active", freshAdmin))).GetProperty("items").EnumerateArray());
        await AssertProblemAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend", new { days = 3, reason = "late" }, freshAdmin), 422, "SUBSCRIPTION_NOT_ACTIVE");
        Assert.Equal(0, (await OkJsonAsync(await GetAsync($"{Base}/subscription-plans", freshAdmin))).EnumerateArray()
            .Single(p => p.GetProperty("id").GetInt32() == PremiumPlanId).GetProperty("activeSubscribers").GetInt32());
    }

    [Fact]
    public async Task Given_CancelledSubscription_When_OwnerBuysAgain_Then_NewRowStartsNowAndCancelledStaysCancelled()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, token) = await NewOwnerAsync();
        await BuyAsync(token);
        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "A" }, token)).StatusCode);

        await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/cancel", new { reason = "refund by hand" }, admin));
        var free = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", token));
        Assert.True(free.GetProperty("isFree").GetBoolean());
        Assert.Equal(1, free.GetProperty("maxVaults").GetInt32());
        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "B" }, token), 422, "PLAN_VAULT_LIMIT_REACHED");

        Time.Advance(TimeSpan.FromDays(2));
        token = await LoginTokenAsync(owner.Email);
        admin = await LoginTokenAsync((await WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Roles.Any(r => r.RoleName == RoleNames.Admin)))).Email);
        await BuyAsync(token);

        var detail = await OkJsonAsync(await GetAsync($"{Base}/subscriptions/{owner.UserId}", admin));
        Assert.False(detail.GetProperty("current").GetProperty("isFree").GetBoolean());
        Assert.Equal(Now.AddDays(30), detail.GetProperty("current").GetProperty("endDate").GetDateTime().ToUniversalTime());
        var history = detail.GetProperty("history").EnumerateArray().Select(h => h.GetProperty("status").GetString()).ToList();
        Assert.Equal(["Active", "Cancelled"], history);
        var paymentSubs = await WithDbAsync(db => db.PaymentTransactions.AsNoTracking().OrderBy(p => p.TransactionId).Select(p => p.SubscriptionId).ToListAsync());
        Assert.Equal(2, paymentSubs.Distinct().Count()); // the second payment points at the new row, not the cancelled one
        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "B" }, token)).StatusCode);
    }

    [Fact]
    public async Task Given_TwoLivePaidRows_When_Cancel_Then_BothCancelledWithOneAuditEachAndOthersUntouched()
    {
        var (adminUser, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        var (bystander, bystanderToken) = await NewOwnerAsync("Bystander", "bystander");
        var goldId = await CreatePlanAsync(admin, NewPlan("Gold"));
        var s1 = await SeedSubscriptionAsync(owner.UserId, PremiumPlanId, TimeSpan.FromDays(-2), TimeSpan.FromDays(5));
        var s2 = await SeedSubscriptionAsync(owner.UserId, goldId, TimeSpan.FromDays(-1), TimeSpan.FromDays(8));
        await OkJsonAsync(await GrantAsync(admin, bystander.UserId, PremiumPlanId));

        await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/cancel", new { reason = "  duplicate payment  " }, admin));

        var audits = await AuditsAsync("Admin.SubscriptionCancelled");
        Assert.Equal(new[] { s1, s2 }.OrderBy(x => x), audits.Select(a => a.EntityId!.Value).OrderBy(x => x));
        Assert.All(audits, a =>
        {
            Assert.Equal(adminUser.UserId, a.UserId);
            Assert.Contains("reason=duplicate payment", a.Details); // trimmed
        });
        Assert.All(await WithDbAsync(db => db.UserSubscriptions.AsNoTracking().Where(s => s.UserId == owner.UserId).ToListAsync()), s => Assert.Equal(UserSubscriptionStatus.Cancelled, s.Status));
        Assert.Equal("Premium", (await OkJsonAsync(await GetAsync("/api/v1/me/subscription", bystanderToken))).GetProperty("planName").GetString());
    }

    [Fact]
    public async Task Given_InactiveOrFreePlan_When_Grant_Then_RejectedWithoutWrites()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        await OkJsonAsync(await PostJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}/deactivate", null, admin));
        var baseline = await AdminAuditCountAsync();

        await AssertProblemAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId), 422, "PLAN_NOT_PURCHASABLE");
        await AssertProblemAsync(await GrantAsync(admin, owner.UserId, FreePlanId), 422, "FREE_PLAN_NOT_GRANTABLE");

        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync()));
        Assert.Equal(baseline, await AdminAuditCountAsync());
    }

    [Fact]
    public async Task Given_PlanDeactivatedWhileSubscribed_When_OwnerReads_Then_BenefitsKeptUntilExpiry()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, token) = await NewOwnerAsync();
        await OkJsonAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId));

        await OkJsonAsync(await PostJsonAsync($"{Base}/subscription-plans/{PremiumPlanId}/deactivate", null, admin));

        var mine = await OkJsonAsync(await GetAsync("/api/v1/me/subscription", token));
        Assert.Equal("Premium", mine.GetProperty("planName").GetString());
        Assert.False(mine.GetProperty("isFree").GetBoolean());
        // Extending is still possible (it is not a purchase), granting the now inactive plan is not.
        await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend", new { days = 2, reason = "x" }, admin));
        await AssertProblemAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId), 422, "PLAN_NOT_PURCHASABLE");
    }

    [Fact]
    public async Task Given_DurationBoundaries_When_GrantAndExtend_Then_EdgesHonoured()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();

        var max = await OkJsonAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId, days: 3650));
        Assert.Equal(Now.AddDays(3650), max.GetProperty("current").GetProperty("endDate").GetDateTime().ToUniversalTime());
        await AssertValidationAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId, days: 3651), "durationDays");
        await AssertValidationAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId, days: -1), "durationDays");
        var ext = await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend", new { days = 3650, reason = "x" }, admin));
        Assert.Equal(Now.AddDays(7300), ext.GetProperty("current").GetProperty("endDate").GetDateTime().ToUniversalTime());
        await AssertValidationAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend", new { days = -3, reason = "x" }, admin), "days");
        Assert.Equal(2, (await AuditsAsync("Admin.SubscriptionGranted")).Count + (await AuditsAsync("Admin.SubscriptionExtended")).Count);
    }

    [Fact]
    public async Task Given_ParallelExtends_When_Racing_Then_NoServerErrorAndEndDateMatchesSuccesses()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, token) = await NewOwnerAsync();
        await OkJsonAsync(await GrantAsync(admin, owner.UserId, PremiumPlanId));

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend", new { days = 5, reason = "race" }, admin)));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"Got {(int)r.StatusCode}"));
        var ok = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        Assert.True(ok >= 1);
        var end = (await OkJsonAsync(await GetAsync("/api/v1/me/subscription", token))).GetProperty("endDate").GetDateTime().ToUniversalTime();
        Assert.Equal(Now.AddDays(30 + 5 * ok), end); // no lost update
        Assert.Equal(ok, (await AuditsAsync("Admin.SubscriptionExtended")).Count);
    }

    [Fact]
    public async Task Given_ListFilters_When_Combined_Then_IntersectAndPagingBoundsEnforced()
    {
        var (_, admin) = await SeedAdminAsync();
        var (a, _) = await NewOwnerAsync("Alpha Person", "alpha");
        var (b, _) = await NewOwnerAsync("Beta Person", "beta");
        var goldId = await CreatePlanAsync(admin, NewPlan("Gold"));
        await GrantAsync(admin, a.UserId, PremiumPlanId);
        Time.Advance(TimeSpan.FromMinutes(5));
        await GrantAsync(admin, b.UserId, goldId);

        async Task<List<int>> UsersAsync(string q)
            => (await OkJsonAsync(await GetAsync($"{Base}/subscriptions?{q}", admin))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("userId").GetInt32()).ToList();

        Assert.Equal([b.UserId, a.UserId], await UsersAsync(string.Empty)); // newest first
        Assert.Equal([b.UserId], await UsersAsync($"planId={goldId}&status=Active&search=BETA"));
        Assert.Empty(await UsersAsync($"planId={goldId}&search=alpha"));
        Assert.Empty(await UsersAsync("search=%25")); // LIKE wildcards are literals
        Assert.Empty(await UsersAsync("search=_"));
        Assert.Equal([a.UserId], await UsersAsync($"from={Uri.EscapeDataString(Now.AddMinutes(-10).ToString("O"))}&to={Uri.EscapeDataString(Now.AddMinutes(-1).ToString("O"))}"));
        Assert.Equal([a.UserId], await UsersAsync($"to={Uri.EscapeDataString(Now.AddMinutes(-5).ToString("O"))}")); // inclusive end
        await AssertValidationAsync(await GetAsync($"{Base}/subscriptions?from={Uri.EscapeDataString(Now.ToString("O"))}&to={Uri.EscapeDataString(Now.AddMinutes(-1).ToString("O"))}", admin));

        var paged = await OkJsonAsync(await GetAsync($"{Base}/subscriptions?page=2&pageSize=1", admin));
        Assert.Equal(2, paged.GetProperty("totalCount").GetInt32());
        Assert.Equal([a.UserId], paged.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("userId").GetInt32()).ToList());
        Assert.Empty((await OkJsonAsync(await GetAsync($"{Base}/subscriptions?page=100000&pageSize=100", admin))).GetProperty("items").EnumerateArray());
        foreach (var bad in new[] { "page=0", "page=-1", "page=100001", "pageSize=0", "pageSize=101", "page=abc", "pageSize=1.5" })
        {
            Assert.True(HttpStatusCode.BadRequest == (await GetAsync($"{Base}/subscriptions?{bad}", admin)).StatusCode, bad);
        }
    }
}

/// <summary>Admin payment list/detail, failure-reason mapping and the Owner-side view.</summary>
public sealed class AdminBillingPaymentRiskTests : BillingRiskTestBase
{
    private static readonly (string Code, string Reason)[] DocumentedReasons =
    [
        ("07", "Trừ tiền thành công nhưng giao dịch bị nghi ngờ (gian lận, bất thường)."),
        ("09", "Thẻ/tài khoản chưa đăng ký dịch vụ Internet Banking tại ngân hàng."),
        ("10", "Khách hàng xác thực thông tin thẻ/tài khoản sai quá 3 lần."),
        ("11", "Đã hết thời gian chờ thanh toán."),
        ("12", "Thẻ/tài khoản của khách hàng bị khóa."),
        ("13", "Khách hàng nhập sai mật khẩu xác thực giao dịch (OTP)."),
        ("24", "Khách hàng đã hủy giao dịch."),
        ("51", "Tài khoản không đủ số dư để thực hiện giao dịch."),
        ("65", "Tài khoản đã vượt quá hạn mức giao dịch trong ngày."),
        ("75", "Ngân hàng thanh toán đang bảo trì."),
        ("79", "Khách hàng nhập sai mật khẩu thanh toán quá số lần quy định."),
        ("99", "Lỗi khác không xác định từ VNPay."),
    ];

    private const string Generic = "Thanh toán không thành công (mã lỗi không xác định).";

    [Fact]
    public async Task Given_EveryDocumentedResponseCode_When_IpnFails_Then_AdminAndOwnerSeeExactVietnameseReason()
    {
        var (_, admin) = await SeedAdminAsync();
        var (_, token) = await NewOwnerAsync();
        var cases = DocumentedReasons.Select(c => (c.Code, Reason: (string?)c.Reason))
            .Concat([("88", Generic), ("00", Generic), ("", Generic)]) // unknown code; "00" with a failing transaction status; empty code
            .Concat([("<missing>", Generic)])
            .ToList();
        var made = new List<(long Id, string Code, string? Reason)>();

        foreach (var (code, reason) in cases)
        {
            var p = await CreatePaymentAsync(token);
            string query = code switch
            {
                "<missing>" => Signed(p.TxnRef, p.Amount, responseCode: null, transactionStatus: "02"),
                _ => Signed(p.TxnRef, p.Amount, responseCode: code, transactionStatus: "02"),
            };
            Assert.Contains("\"00\"", await IpnAsync(query));
            made.Add((p.TransactionId, code, reason));
        }

        foreach (var (id, code, reason) in made)
        {
            var detail = await OkJsonAsync(await GetAsync($"{Base}/payments/{id}", admin));
            Assert.Equal("Failed", detail.GetProperty("status").GetString());
            Assert.True(reason == detail.GetProperty("failureReason").GetString(), $"code '{code}'");
            Assert.Equal("Ipn", detail.GetProperty("confirmedBy").GetString());
            Assert.Equal("NCB", detail.GetProperty("bankCode").GetString());
        }

        var mine = (await OkJsonAsync(await GetAsync("/api/v1/payments?pageSize=100", token))).GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("transactionId").GetInt64(), i => i.GetProperty("failureReason").GetString());
        foreach (var (id, code, reason) in made)
        {
            Assert.True(reason == mine[id], $"owner view code '{code}'");
        }
    }

    [Fact]
    public async Task Given_PendingSuccessAndFailed_When_Reading_Then_FailureReasonOnlyForFailedAndConfirmedByMatchesChannel()
    {
        var (_, admin) = await SeedAdminAsync();
        var (_, token) = await NewOwnerAsync();
        var pending = await CreatePaymentAsync(token);
        var ipnOk = await CreatePaymentAsync(token);
        var returnOk = await CreatePaymentAsync(token);
        var returnFailed = await CreatePaymentAsync(token);
        await IpnAsync(Signed(ipnOk.TxnRef, ipnOk.Amount));
        await AssertStatusAsync(await GetAsync($"/api/v1/payments/vnpay/return?{Signed(returnOk.TxnRef, returnOk.Amount)}", token), HttpStatusCode.OK);
        await AssertStatusAsync(await GetAsync($"/api/v1/payments/vnpay/return?{Signed(returnFailed.TxnRef, returnFailed.Amount, "51", "02")}", token), HttpStatusCode.OK);

        async Task<JsonElement> D(long id) => await OkJsonAsync(await GetAsync($"{Base}/payments/{id}", admin));
        var p = await D(pending.TransactionId);
        Assert.Equal(JsonValueKind.Null, p.GetProperty("failureReason").ValueKind);
        Assert.Equal(JsonValueKind.Null, p.GetProperty("confirmedBy").ValueKind);
        Assert.Equal(JsonValueKind.Null, p.GetProperty("bankCode").ValueKind);
        Assert.Equal(JsonValueKind.Null, p.GetProperty("vnpTransactionNo").ValueKind);
        var i = await D(ipnOk.TransactionId);
        Assert.Equal("Ipn", i.GetProperty("confirmedBy").GetString());
        Assert.Equal(JsonValueKind.Null, i.GetProperty("failureReason").ValueKind);
        var r = await D(returnOk.TransactionId);
        Assert.Equal("Return", r.GetProperty("confirmedBy").GetString());
        Assert.Equal("Success", r.GetProperty("status").GetString());
        var f = await D(returnFailed.TransactionId);
        Assert.Equal("Return", f.GetProperty("confirmedBy").GetString());
        Assert.Equal("Tài khoản không đủ số dư để thực hiện giao dịch.", f.GetProperty("failureReason").GetString());

        // A late IPN for an already-finalized payment does not rewrite who confirmed it.
        Assert.Contains("\"02\"", await IpnAsync(Signed(returnOk.TxnRef, returnOk.Amount)));
        Assert.Equal("Return", (await D(returnOk.TransactionId)).GetProperty("confirmedBy").GetString());
    }

    [Fact]
    public async Task Given_ManyPayments_When_FiltersCombinedAndPaged_Then_ResultsIntersectAndBoundsEnforced()
    {
        var (_, admin) = await SeedAdminAsync();
        var (a, tokenA) = await NewOwnerAsync("Alice Anders", "alice");
        var (b, tokenB) = await NewOwnerAsync("Bob Brown", "bob");
        var goldId = await CreatePlanAsync(admin, NewPlan("Gold", price: 10000m));
        var a1 = await CreatePaymentAsync(tokenA); // Pending
        Time.Advance(TimeSpan.FromMinutes(1));
        var a2 = await CreatePaymentAsync(tokenA, goldId);
        Time.Advance(TimeSpan.FromMinutes(1));
        var b1 = await CreatePaymentAsync(tokenB);
        await IpnAsync(Signed(a2.TxnRef, a2.Amount, "00", "00", "77770001"));
        await IpnAsync(Signed(b1.TxnRef, b1.Amount, "24", "02", "88880002"));

        async Task<List<long>> Ids(string q)
            => (await OkJsonAsync(await GetAsync($"{Base}/payments?{q}", admin))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("transactionId").GetInt64()).ToList();

        Assert.Equal([b1.TransactionId, a2.TransactionId, a1.TransactionId], await Ids(string.Empty));
        Assert.Equal([a2.TransactionId], await Ids($"userId={a.UserId}&status=Success"));
        Assert.Equal([a2.TransactionId], await Ids($"userId={a.UserId}&planId={goldId}&search=ANDERS&status=success"));
        Assert.Empty(await Ids($"userId={b.UserId}&status=Success"));
        Assert.Empty(await Ids($"userId={a.UserId}&planId={goldId}&status=Pending"));
        Assert.Equal([a1.TransactionId], await Ids($"userId={a.UserId}&status=Pending&transactionCode={a1.TxnRef[..12]}"));
        Assert.Equal([a2.TransactionId], await Ids("transactionCode=77770001"));
        Assert.Equal([b1.TransactionId], await Ids("transactionCode=88880002&search=brown"));
        Assert.Empty(await Ids("transactionCode=77770001&search=brown"));
        Assert.Empty(await Ids("search=%25"));
        Assert.Empty(await Ids("search=_"));
        Assert.Empty(await Ids("transactionCode=%25"));
        Assert.Empty(await Ids("userId=999999"));
        Assert.Empty(await Ids("planId=999999"));

        // Date range: inclusive ends, unspecified kind is read as UTC, from > to is a 400.
        var created = await WithDbAsync(db => db.PaymentTransactions.AsNoTracking().OrderBy(p => p.TransactionId).Select(p => p.CreatedAt).ToListAsync());
        string Iso(DateTime d) => Uri.EscapeDataString(d.ToString("O"));
        Assert.Equal([a2.TransactionId], await Ids($"from={Iso(created[1])}&to={Iso(created[1])}"));
        Assert.Equal([a2.TransactionId], await Ids($"from={Uri.EscapeDataString(created[1].ToString("yyyy-MM-ddTHH:mm:ss"))}&to={Uri.EscapeDataString(created[1].AddSeconds(1).ToString("yyyy-MM-ddTHH:mm:ss"))}"));
        Assert.Equal(3, (await Ids($"from={Iso(created[0])}&to={Iso(created[2])}")).Count);
        await AssertValidationAsync(await GetAsync($"{Base}/payments?from={Iso(created[2])}&to={Iso(created[0])}", admin));

        // Paging.
        var page2 = await OkJsonAsync(await GetAsync($"{Base}/payments?page=2&pageSize=2", admin));
        Assert.Equal(3, page2.GetProperty("totalCount").GetInt32());
        Assert.Equal([a1.TransactionId], page2.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("transactionId").GetInt64()).ToList());
        Assert.Empty((await OkJsonAsync(await GetAsync($"{Base}/payments?page=100000", admin))).GetProperty("items").EnumerateArray());
        Assert.Equal(3, (await Ids("pageSize=100")).Count);
        foreach (var bad in new[] { "page=0", "page=-1", "page=100001", "pageSize=0", "pageSize=101", "pageSize=-1", "page=x", "planId=0", "userId=-1" })
        {
            Assert.True(HttpStatusCode.BadRequest == (await GetAsync($"{Base}/payments?{bad}", admin)).StatusCode, bad);
        }
    }

    [Fact]
    public async Task Given_UnknownPaymentIds_When_GetDetail_Then_404()
    {
        var (_, admin) = await SeedAdminAsync();

        foreach (var id in new[] { "0", "-1", "999999", "9223372036854775807" })
        {
            await AssertProblemAsync(await GetAsync($"{Base}/payments/{id}", admin), 404, "NOT_FOUND");
        }

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"{Base}/payments/abc", admin)).StatusCode);
    }

    [Fact]
    public async Task Given_TwoOwners_When_OwnerListsPayments_Then_NoOtherUsersDataOrAdminOnlyFields()
    {
        var (_, admin) = await SeedAdminAsync();
        var (a, tokenA) = await NewOwnerAsync("Aaa Owner", "aaa");
        var (b, tokenB) = await NewOwnerAsync("Bbb Owner", "bbb");
        var pa = await CreatePaymentAsync(tokenA);
        var pb = await CreatePaymentAsync(tokenB);
        await IpnAsync(Signed(pb.TxnRef, pb.Amount, "24", "02", "55550005"));

        var raw = await (await GetAsync("/api/v1/payments?pageSize=100", tokenA)).Content.ReadAsStringAsync();

        Assert.Contains(pa.TxnRef, raw);
        Assert.DoesNotContain(pb.TxnRef, raw);
        Assert.DoesNotContain("55550005", raw);
        Assert.DoesNotContain(b.Email, raw);
        Assert.DoesNotContain("Bbb Owner", raw);
        Assert.DoesNotContain("userEmail", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("confirmedBy", raw, StringComparison.OrdinalIgnoreCase);
        // Another owner's payment id is not readable through the admin-only detail either.
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync($"{Base}/payments/{pb.TransactionId}", tokenA)).StatusCode);
        Assert.Equal(1, (await JsonAsync(await GetAsync("/api/v1/payments", tokenA))).GetProperty("totalCount").GetInt32());
        Assert.True(a.UserId != b.UserId && pa.TransactionId != pb.TransactionId);
    }

    [Fact]
    public async Task Given_PaymentAndSubscriptionResponses_When_Serialized_Then_NeverContainSecretsOrStoragePaths()
    {
        var (_, admin) = await SeedAdminAsync();
        var (_, token) = await NewOwnerAsync();
        var p = await CreatePaymentAsync(token);
        await IpnAsync(Signed(p.TxnRef, p.Amount));

        foreach (var path in new[] { $"{Base}/payments", $"{Base}/payments/{p.TransactionId}", $"{Base}/subscriptions", $"{Base}/subscription-plans", $"{Base}/integrations/vnpay" })
        {
            var raw = await (await GetAsync(path, admin)).Content.ReadAsStringAsync();
            Assert.DoesNotContain(HashSecret, raw);
            Assert.DoesNotContain("vnp_SecureHash", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("hashSecret", raw, StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>returnUrl allowlist: open-redirect resistance on POST /payments/vnpay.</summary>
public sealed class AdminBillingReturnUrlRiskTests : BillingRiskTestBase
{
    private async Task<HttpResponseMessage> PayWithAsync(string token, string? returnUrl)
        => await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId, returnUrl }, token);

    [Theory]
    [InlineData("https://digital-vault-psi.vercel.app@evil.example/payment/vnpay-return")]
    [InlineData("https://evil.example@digital-vault-psi.vercel.app/payment/vnpay-return")]
    [InlineData("https://user:pass@digital-vault-psi.vercel.app/payment/vnpay-return")]
    [InlineData("http://digital-vault-psi.vercel.app/payment/vnpay-return")]
    [InlineData("https://digital-vault-psi.vercel.app:8443/payment/vnpay-return")]
    [InlineData("https://digital-vault-psi.vercel.app:444/payment/vnpay-return")]
    [InlineData("https://localhost:50808/payment/vnpay-return")]
    [InlineData("http://localhost:50809/payment/vnpay-return")]
    [InlineData("http://localhost/payment/vnpay-return")]
    [InlineData("http://127.0.0.1:50808/payment/vnpay-return")]
    [InlineData("https://digital-vault-psi.vercel.app/payment/vnpay-return/extra")]
    [InlineData("https://digital-vault-psi.vercel.app/payment/vnpay-return.")]
    [InlineData("https://digital-vault-psi.vercel.app/payment/vnpay-return;a=b")]
    [InlineData("https://digital-vault-psi.vercel.app/payment/vnpay-returnx")]
    [InlineData("https://digital-vault-psi.vercel.app/payment/vnpay-return?next=https://evil.example")]
    [InlineData("https://digital-vault-psi.vercel.app/payment/vnpay-return#x")]
    [InlineData("https://digital-vault-psi.vercel.app/payment/vnpay-return/../../evil")]
    [InlineData("https://digital-vault-psi.vercel.app/payment/%2e%2e/evil")]
    [InlineData("https://digital-vault-psi.vercel.app.evil.example/payment/vnpay-return")]
    [InlineData("https://evil-digital-vault-psi.vercel.app/payment/vnpay-return")]
    [InlineData("https://digital-vault-psi.vercel.app%2eevil.example/payment/vnpay-return")]
    [InlineData("https://digital-vault-psi.vercel.аpp/payment/vnpay-return")] // Cyrillic a in the TLD
    [InlineData("//evil.example/payment/vnpay-return")]
    [InlineData("///digital-vault-psi.vercel.app/payment/vnpay-return")]
    [InlineData("/payment/vnpay-return")]
    [InlineData("payment/vnpay-return")]
    [InlineData("javascript:alert(1)")]
    [InlineData("JaVaScRiPt:alert(1)//https://digital-vault-psi.vercel.app/payment/vnpay-return")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://digital-vault-psi.vercel.app/payment/vnpay-return")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("https://")]
    [InlineData("https:digital-vault-psi.vercel.app")]
    [InlineData("localhost:50808/payment/vnpay-return")]
    public async Task Given_HostileReturnUrl_When_CreatePayment_Then_400InvalidReturnUrlAndNoRow(string hostile)
    {
        var (_, token) = await NewOwnerAsync();
        var before = await WithDbAsync(db => db.PaymentTransactions.CountAsync());

        var response = await PayWithAsync(token, hostile);

        // Either rejected, or (only for URLs that normalize to an allowlisted one) the signed URL must be the allowlisted value itself.
        if (response.StatusCode == HttpStatusCode.OK)
        {
            var url = new Uri((await JsonAsync(response)).GetProperty("paymentUrl").GetString()!);
            var sent = HttpUtility.ParseQueryString(url.Query)["vnp_ReturnUrl"];
            Assert.Fail($"'{hostile}' was accepted and produced vnp_ReturnUrl='{sent}'");
        }

        await AssertProblemAsync(response, 400, "INVALID_RETURN_URL");
        Assert.Equal(before, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));
        Assert.DoesNotContain("evil", await response.Content.ReadAsStringAsync()); // the rejected value is never echoed back
    }

    [Theory]
    [InlineData("HTTPS://DIGITAL-VAULT-PSI.VERCEL.APP/PAYMENT/VNPAY-RETURN", ReturnB)]
    [InlineData("  https://digital-vault-psi.vercel.app/payment/vnpay-return///  ", ReturnB)]
    [InlineData("http://LOCALHOST:50808/payment/vnpay-return/", ReturnA)]
    [InlineData("https://digital-vault-psi.vercel.app:443/payment/vnpay-return", ReturnB)]
    [InlineData("https://digital-vault-psi.vercel.app/payment/../payment/vnpay-return", ReturnB)]
    public async Task Given_EquivalentSpellingOfAllowedUrl_When_CreatePayment_Then_OnlyTheAllowlistedValueIsSigned(string input, string expected)
    {
        var (_, token) = await NewOwnerAsync();

        var p = await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId, returnUrl = input }, token);

        await AssertStatusAsync(p, HttpStatusCode.OK);
        var query = HttpUtility.ParseQueryString(new Uri((await JsonAsync(p)).GetProperty("paymentUrl").GetString()!).Query);
        Assert.Equal(expected, query["vnp_ReturnUrl"]); // never the caller's spelling
        var dict = query.AllKeys.ToDictionary(k => k!, k => query[k]!, StringComparer.Ordinal);
        Assert.True(VnPaySigner.Verify(dict, HashSecret));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Given_NullEmptyOrBlankReturnUrl_When_CreatePayment_Then_DefaultIsUsed(string? value)
    {
        var (_, token) = await NewOwnerAsync();

        var p = await PayWithAsync(token, value);

        await AssertStatusAsync(p, HttpStatusCode.OK);
        var query = HttpUtility.ParseQueryString(new Uri((await JsonAsync(p)).GetProperty("paymentUrl").GetString()!).Query);
        Assert.Equal(ReturnA, query["vnp_ReturnUrl"]);
    }

    [Fact]
    public async Task Given_EmptyQuerySpelling_When_CreatePayment_Then_RejectedOrCanonicalAllowlistedValueSigned()
    {
        var (_, token) = await NewOwnerAsync();

        var response = await PayWithAsync(token, ReturnB + "?");

        if (response.StatusCode == HttpStatusCode.OK)
        {
            var q = HttpUtility.ParseQueryString(new Uri((await JsonAsync(response)).GetProperty("paymentUrl").GetString()!).Query);
            Assert.Equal(ReturnB, q["vnp_ReturnUrl"]);
        }
        else
        {
            await AssertProblemAsync(response, 400, "INVALID_RETURN_URL");
        }
    }

    [Fact]
    public async Task Given_OverlongReturnUrl_When_CreatePayment_Then_400AndNoRow()
    {
        var (_, token) = await NewOwnerAsync();

        var response = await PayWithAsync(token, ReturnB + "/" + new string('a', 600));

        await AssertValidationAsync(response, "returnUrl");
        Assert.Equal(0, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));
    }

    [Fact]
    public async Task Given_RejectedReturnUrl_When_OtherUserTriesSameFlow_Then_NothingLeaksAcrossUsers()
    {
        var (_, owner) = await NewOwnerAsync();
        var (_, executor) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);

        Assert.Equal(HttpStatusCode.Forbidden, (await PayWithAsync(executor, ReturnA)).StatusCode);
        await AssertProblemAsync(await PayWithAsync(owner, "https://evil.example/x"), 400, "INVALID_RETURN_URL");
        Assert.Equal(0, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));
    }
}

/// <summary>VNPay check with a misconfigured host (short TmnCode, bad URLs, extra allowed URLs).</summary>
public sealed class AdminVnPayMisconfiguredRiskTests : AdminIntegrationTestBase
{
    private const string Secret = "misconfig-secret-QWERTY-123456";

    protected override IDictionary<string, string?>? ExtraConfigOverrides => new Dictionary<string, string?>
    {
        ["VnPay:TmnCode"] = "AB12",
        ["VnPay:HashSecret"] = Secret,
        ["VnPay:BaseUrl"] = "not-a-url",
        ["VnPay:ReturnUrl"] = "ftp://example.com/return",
        ["VnPay:AllowedReturnUrls:0"] = "https://extra.example.com/pay-return",
    };

    [Fact]
    public async Task Given_BadUrlsAndShortTmnCode_When_StatusAndCheck_Then_FailedChecksMaskedAndNoSecret()
    {
        var (_, admin) = await SeedAdminAsync();

        var statusRaw = await (await GetAsync($"{Base}/integrations/vnpay", admin)).Content.ReadAsStringAsync();
        var checkResponse = await PostJsonAsync($"{Base}/integrations/vnpay/check", null, admin);
        var checkRaw = await checkResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, checkResponse.StatusCode);
        var check = JsonDocument.Parse(checkRaw).RootElement;

        Assert.False(check.GetProperty("ok").GetBoolean());
        var failed = check.GetProperty("checks").EnumerateArray().Where(c => !c.GetProperty("ok").GetBoolean()).Select(c => c.GetProperty("name").GetString()).ToList();
        Assert.Equal(["BaseUrl", "ReturnUrl"], failed.OrderBy(x => x));
        Assert.Equal("****", check.GetProperty("tmnCodeMasked").GetString());
        var status = JsonDocument.Parse(statusRaw).RootElement;
        Assert.Equal("****", status.GetProperty("tmnCodeMasked").GetString());
        var allowed = status.GetProperty("allowedReturnUrls").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("https://extra.example.com/pay-return", allowed);
        Assert.Contains("http://localhost:50808/payment/vnpay-return", allowed);
        Assert.Contains("https://digital-vault-psi.vercel.app/payment/vnpay-return", allowed);

        foreach (var raw in new[] { statusRaw, checkRaw })
        {
            Assert.DoesNotContain(Secret, raw);
            Assert.DoesNotContain(Secret[..8], raw);
            Assert.DoesNotContain("secret", string.Join(",", JsonDocument.Parse(raw).RootElement.EnumerateObject().Select(p => p.Name)), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("AB12", raw); // short TmnCode is hidden completely
        }

        var audit = (await AuditsAsync("Admin.VnPayChecked")).Single();
        Assert.Equal("Failure", audit.Result);
        Assert.Contains("BaseUrl", audit.Details);
        Assert.DoesNotContain(Secret, audit.Details ?? string.Empty);
        Assert.Null(audit.EntityId);
        Assert.Equal("Integration", audit.EntityType);
    }

    [Fact]
    public async Task Given_ConfiguredExtraReturnUrl_When_CreatePayment_Then_ExtraAcceptedAndNonHttpDefaultStillRejected()
    {
        var (_, token) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);

        var extra = await PostJsonAsync("/api/v1/payments/vnpay", new { planId = 2, returnUrl = "https://extra.example.com/pay-return" }, token);
        await AssertStatusAsync(extra, HttpStatusCode.OK);
        var rawUrl = (await JsonAsync(extra)).GetProperty("paymentUrl").GetString()!; // BaseUrl is deliberately not a valid URL here
        var q = HttpUtility.ParseQueryString(rawUrl[(rawUrl.IndexOf('?') + 1)..]);
        Assert.Equal("https://extra.example.com/pay-return", q["vnp_ReturnUrl"]);

        // The misconfigured ftp default is in the allowed set but a non-http(s) URL must still never be accepted.
        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = 2, returnUrl = "ftp://example.com/return" }, token), 400, "INVALID_RETURN_URL");
    }
}

/// <summary>Nothing configured: status, check and the Owner payment endpoint must agree and fail safely.</summary>
public sealed class AdminVnPayUnconfiguredRiskTests : AdminIntegrationTestBase
{
    protected override IDictionary<string, string?>? ExtraConfigOverrides => new Dictionary<string, string?>
    {
        ["VnPay:TmnCode"] = string.Empty,
        ["VnPay:HashSecret"] = string.Empty,
    };

    [Fact]
    public async Task Given_NothingConfigured_When_StatusCheckAndPay_Then_ReportedMissingAndPaymentIs503()
    {
        var (_, admin) = await SeedAdminAsync();
        var (_, owner) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);

        var status = await OkJsonAsync2(await GetAsync($"{Base}/integrations/vnpay", admin));
        Assert.False(status.GetProperty("configured").GetBoolean());
        Assert.Equal(["TmnCode", "HashSecret"], status.GetProperty("missingItems").EnumerateArray().Select(x => x.GetString()).ToList());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("tmnCodeMasked").ValueKind);

        var check = await OkJsonAsync2(await PostJsonAsync($"{Base}/integrations/vnpay/check", null, admin));
        Assert.False(check.GetProperty("ok").GetBoolean());
        var byName = check.GetProperty("checks").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("ok").GetBoolean());
        Assert.False(byName["TmnCode"]);
        Assert.False(byName["HashSecret"]);
        Assert.True(byName["BaseUrl"]);
        Assert.False(byName["SignatureRoundTrip"]);

        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = 2 }, owner), 503, "PAYMENT_NOT_CONFIGURED");
        Assert.Equal(0, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));
        Assert.Equal("Failure", (await AuditsAsync("Admin.VnPayChecked")).Single().Result);
        Assert.Contains("\"97\"", await (await GetAsync("/api/v1/payments/vnpay/ipn?vnp_TxnRef=x&vnp_SecureHash=abc")).Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> OkJsonAsync2(HttpResponseMessage response)
    {
        await AssertStatusAsync(response, HttpStatusCode.OK);
        return await JsonAsync(response);
    }
}

/// <summary>ReturnUrl blanked in configuration: the Admin status says "not configured"; Owner payments must not send an empty return URL.</summary>
public sealed class AdminVnPayBlankReturnUrlRiskTests : AdminIntegrationTestBase
{
    protected override IDictionary<string, string?>? ExtraConfigOverrides => new Dictionary<string, string?>
    {
        ["VnPay:TmnCode"] = "RISKTMN1",
        ["VnPay:HashSecret"] = "blank-return-secret-123456",
        ["VnPay:ReturnUrl"] = string.Empty,
    };

    [Fact]
    public async Task Given_BlankReturnUrlConfig_When_StatusAndDefaultPayment_Then_ConsistentAndNoEmptyReturnUrlSent()
    {
        var (_, admin) = await SeedAdminAsync();
        var (_, owner) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);

        var status = await JsonAsync(await GetAsync($"{Base}/integrations/vnpay", admin));
        Assert.False(status.GetProperty("configured").GetBoolean());
        Assert.Contains("ReturnUrl", status.GetProperty("missingItems").EnumerateArray().Select(x => x.GetString()));
        var check = await JsonAsync(await PostJsonAsync($"{Base}/integrations/vnpay/check", null, admin));
        Assert.False(check.GetProperty("ok").GetBoolean());

        // Admin says "not configured": a payment without returnUrl must not be created with an empty vnp_ReturnUrl.
        var response = await PostJsonAsync("/api/v1/payments/vnpay", new { planId = 2 }, owner);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            var rawUrl = (await JsonAsync(response)).GetProperty("paymentUrl").GetString()!;
            var q = HttpUtility.ParseQueryString(rawUrl[(rawUrl.IndexOf('?') + 1)..]);
            Assert.False(string.IsNullOrWhiteSpace(q["vnp_ReturnUrl"]), "A payment was created with an empty vnp_ReturnUrl while the Admin status reports ReturnUrl as missing.");
        }
        else
        {
            Assert.True((int)response.StatusCode is 400 or 503, $"Got {(int)response.StatusCode}");
        }
    }
}

/// <summary>Every Admin billing write writes exactly one audit row with actor and reason, in the same transaction; rejected calls write none.</summary>
public sealed class AdminBillingAuditRiskTests : BillingRiskTestBase
{
    [Fact]
    public async Task Given_EachAdminWrite_When_Succeeds_Then_ExactlyOneAuditWithActorEntityAndReason()
    {
        var (adminUser, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        var seen = await AdminAuditCountAsync();

        async Task<AuditLog> OneNewAsync(string action, string entityType)
        {
            var all = await WithDbAsync(db => db.AuditLogs.AsNoTracking().Where(a => a.Action.StartsWith("Admin.")).OrderBy(a => a.LogId).ToListAsync());
            Assert.Equal(seen + 1, all.Count);
            seen = all.Count;
            var row = all[^1];
            Assert.Equal(action, row.Action);
            Assert.Equal(entityType, row.EntityType);
            Assert.Equal(adminUser.UserId, row.UserId);
            Assert.Equal("Success", row.Result);
            Assert.NotNull(row.EntityId);
            return row;
        }

        var goldId = await CreatePlanAsync(admin, NewPlan("Gold"));
        Assert.Equal(goldId, (await OneNewAsync("Admin.PlanCreated", "SubscriptionPlan")).EntityId);

        await OkJsonAsync(await PutJsonAsync($"{Base}/subscription-plans/{goldId}", PlanBody("Gold", 250000m, 15, 20, 5_000_000_000L), admin));
        var upd = await OneNewAsync("Admin.PlanUpdated", "SubscriptionPlan");
        Assert.Equal(goldId, upd.EntityId);
        Assert.Contains("price: 199000 -> 250000", upd.Details);

        await OkJsonAsync(await PostJsonAsync($"{Base}/subscription-plans/{goldId}/deactivate", null, admin));
        await OneNewAsync("Admin.PlanDeactivated", "SubscriptionPlan");
        await OkJsonAsync(await PostJsonAsync($"{Base}/subscription-plans/{goldId}/activate", null, admin));
        await OneNewAsync("Admin.PlanActivated", "SubscriptionPlan");

        await OkJsonAsync(await GrantAsync(admin, owner.UserId, goldId, reason: "  Compensation: lỗi hệ thống  "));
        var grant = await OneNewAsync("Admin.SubscriptionGranted", "UserSubscription");
        var subId = await WithDbAsync(db => db.UserSubscriptions.Where(s => s.UserId == owner.UserId).Select(s => s.SubscriptionId).SingleAsync());
        Assert.Equal(subId, grant.EntityId);
        Assert.Contains("reason=Compensation: lỗi hệ thống", grant.Details);
        Assert.DoesNotContain("reason=  ", grant.Details);

        await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend", new { days = 3, reason = "goodwill" }, admin));
        var ext = await OneNewAsync("Admin.SubscriptionExtended", "UserSubscription");
        Assert.Equal(subId, ext.EntityId);
        Assert.Contains("reason=goodwill", ext.Details);

        await OkJsonAsync(await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/cancel", new { reason = "chargeback" }, admin));
        var cancel = await OneNewAsync("Admin.SubscriptionCancelled", "UserSubscription");
        Assert.Equal(subId, cancel.EntityId);
        Assert.Contains("reason=chargeback", cancel.Details);

        // Reads write nothing.
        await GetAsync($"{Base}/subscriptions/{owner.UserId}", admin);
        await GetAsync($"{Base}/subscription-plans", admin);
        await GetAsync($"{Base}/payments", admin);
        Assert.Equal(seen, await AdminAuditCountAsync());
    }

    [Fact]
    public async Task Given_RejectedCalls_When_Validation404409422_Then_NoAuditAndNoPartialWrite()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);
        var planCountBefore = await WithDbAsync(db => db.SubscriptionPlans.CountAsync());

        var attempts = new List<HttpResponseMessage>
        {
            await PostJsonAsync($"{Base}/subscription-plans", NewPlan(price: -1), admin), // 400
            await PostJsonAsync($"{Base}/subscription-plans", NewPlan("premium"), admin), // 409
            await PostJsonAsync($"{Base}/subscription-plans", NewPlan("Second Free", price: 0, days: 0), admin), // 409
            await PutJsonAsync($"{Base}/subscription-plans/999", PlanBody("x", 1m, 1, 1, 1L), admin), // 404
            await PutJsonAsync($"{Base}/subscription-plans/{FreePlanId}", PlanBody("Free", 5m, 5, 1, 1L), admin), // 422
            await PostJsonAsync($"{Base}/subscription-plans/{FreePlanId}/deactivate", null, admin), // 422
            await PostJsonAsync($"{Base}/subscription-plans/999/activate", null, admin), // 404
            await GrantAsync(admin, owner.UserId, PremiumPlanId, reason: ""), // 400
            await GrantAsync(admin, owner.UserId, PremiumPlanId, reason: new string('r', 501)), // 400
            await GrantAsync(admin, owner.UserId, FreePlanId), // 422
            await GrantAsync(admin, owner.UserId, 999), // 404
            await GrantAsync(admin, ben.UserId, PremiumPlanId), // 422
            await GrantAsync(admin, 99999, PremiumPlanId), // 404
            await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend", new { days = 1, reason = "x" }, admin), // 422
            await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/cancel", new { reason = "x" }, admin), // 422
            await PostJsonAsync($"{Base}/subscriptions/{owner.UserId}/extend", new { days = 0, reason = "x" }, admin), // 400
        };

        Assert.All(attempts, r => Assert.True((int)r.StatusCode is >= 400 and < 500, $"Got {(int)r.StatusCode}"));
        Assert.Equal(0, await AdminAuditCountAsync());
        Assert.Equal(planCountBefore, await WithDbAsync(db => db.SubscriptionPlans.CountAsync()));
        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync()));
        var free = await WithDbAsync(db => db.SubscriptionPlans.AsNoTracking().SingleAsync(p => p.PlanId == FreePlanId));
        Assert.Equal("Free", free.PlanName);
        Assert.Equal(0m, free.Price);
    }

    [Fact]
    public async Task Given_MaxLengthReason_When_Grant_Then_SucceedsAndAuditKeepsFullReason()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        var reason = string.Concat(Enumerable.Repeat("0123456789", 50)); // 500 chars

        var response = await GrantAsync(admin, owner.UserId, PremiumPlanId, reason: reason);

        await AssertStatusAsync(response, HttpStatusCode.OK); // 500 chars is valid per the contract; must not be a 500 from the audit column
        var audit = (await AuditsAsync("Admin.SubscriptionGranted")).Single();
        Assert.NotNull(audit.Details);
        Assert.True(audit.Details!.Length <= 1000);
        Assert.Contains(reason, audit.Details);
        var viaApi = await JsonAsync(await GetAsync($"{Base}/audit-logs?action=Admin.SubscriptionGranted", admin));
        Assert.Contains(reason, viaApi.GetProperty("items")[0].GetProperty("details").GetString());
        Assert.Contains("reason=0123456789", audit.Details);
        Assert.Equal(1, await WithDbAsync(db => db.UserSubscriptions.CountAsync()));
    }

    [Fact]
    public async Task Given_LongPlanNameAndManyChanges_When_Update_Then_AuditStillWritten()
    {
        var (_, admin) = await SeedAdminAsync();
        var goldId = await CreatePlanAsync(admin, NewPlan(new string('a', 100), price: 100_000_000_000m, days: 3650, vaults: 99_999, bytes: long.MaxValue - 1));

        var response = await PutJsonAsync($"{Base}/subscription-plans/{goldId}", PlanBody(new string('b', 100), 99_999_999_999m, 3649, 99_998, long.MaxValue - 2), admin);

        await AssertStatusAsync(response, HttpStatusCode.OK);
        var audit = (await AuditsAsync("Admin.PlanUpdated")).Single();
        Assert.True(audit.Details!.Length <= 1000);
    }

    [Fact]
    public async Task Given_AuditLogsEndpoint_When_AllAdminActionsDone_Then_NoSecretAnywhereInDetails()
    {
        var (_, admin) = await SeedAdminAsync();
        var (owner, _) = await NewOwnerAsync();
        await PostJsonAsync($"{Base}/integrations/vnpay/check", null, admin);
        await GrantAsync(admin, owner.UserId, PremiumPlanId, reason: "r");
        await PostJsonAsync($"{Base}/subscription-plans", NewPlan("Gold"), admin);

        var raw = await (await GetAsync($"{Base}/audit-logs?pageSize=100", admin)).Content.ReadAsStringAsync();

        Assert.DoesNotContain(HashSecret, raw);
        Assert.DoesNotContain(HashSecret[..8], raw);
        Assert.DoesNotContain(await WithDbAsync(db => db.Authentications.Select(a => a.PasswordHash).FirstAsync()), raw);
        Assert.Contains("Admin.VnPayChecked", raw);
    }
}
