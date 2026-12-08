using System.Net;
using System.Text.Json;
using System.Web;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Integrations.VnPay;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.Integration.Handover;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Payments;

/// <summary>VNPay payment, IPN, browser return and the Free/Premium limits, on a real host and database.</summary>
public sealed class VnPayIntegrationTests : HandoverIntegrationTestBase
{
    private const string HashSecret = "test-vnpay-hash-secret-0123456789";
    private const string TmnCode = "TESTTMN1";
    private const int FreePlanId = 1;
    private const int PremiumPlanId = 2;

    protected override IDictionary<string, string?>? ExtraConfigOverrides => new Dictionary<string, string?>
    {
        ["VnPay:TmnCode"] = TmnCode,
        ["VnPay:HashSecret"] = HashSecret,
    };

    private async Task<(User User, string Token)> NewOwnerAsync() => await SeedAndLoginAsync("Pay Owner", "payowner", RoleNames.Owner);

    private sealed record Created(long TransactionId, string Url, Dictionary<string, string> Query);

    private async Task<Created> CreatePaymentAsync(string token, int planId = PremiumPlanId)
    {
        var response = await PostJsonAsync("/api/v1/payments/vnpay", new { planId }, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var url = body.GetProperty("paymentUrl").GetString()!;
        var parsed = HttpUtility.ParseQueryString(new Uri(url).Query);
        var query = parsed.AllKeys.ToDictionary(k => k!, k => parsed[k]!, StringComparer.Ordinal);
        return new Created(body.GetProperty("transactionId").GetInt64(), url, query);
    }

    /// <summary>What VNPay would send back: the signed result query string.</summary>
    private static string SignedResult(string txnRef, long amountVnd, string responseCode = "00", string transactionStatus = "00", string? secret = null)
        => VnPaySigner.BuildQuery(new Dictionary<string, string>
        {
            ["vnp_TmnCode"] = TmnCode,
            ["vnp_Amount"] = (amountVnd * 100).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["vnp_TxnRef"] = txnRef,
            ["vnp_TransactionNo"] = "14123456",
            ["vnp_ResponseCode"] = responseCode,
            ["vnp_TransactionStatus"] = transactionStatus,
            ["vnp_BankCode"] = "NCB",
        }, secret ?? HashSecret);

    private async Task GrantPremiumAsync(int userId, TimeSpan? remaining = null)
    {
        var now = Time.GetUtcNow().UtcDateTime;
        await WithDbAsync(async db =>
        {
            db.UserSubscriptions.Add(new UserSubscription
            {
                UserId = userId,
                PlanId = PremiumPlanId,
                StartDate = now.AddDays(-1),
                EndDate = now + (remaining ?? TimeSpan.FromDays(10)),
                Status = UserSubscriptionStatus.Active,
            });
            await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Given_Owner_When_CreatePayment_Then_SignedUrlWithAmountTimes100AndPendingRow()
    {
        var (owner, token) = await NewOwnerAsync();

        var created = await CreatePaymentAsync(token);

        Assert.StartsWith("https://sandbox.vnpayment.vn/paymentv2/vpcpay.html?", created.Url);
        Assert.Contains("vnp_SecureHash=", created.Url);
        Assert.Equal("9900000", created.Query["vnp_Amount"]);
        Assert.Equal(TmnCode, created.Query["vnp_TmnCode"]);
        Assert.Equal("VND", created.Query["vnp_CurrCode"]);
        Assert.Equal("Thanh toan goi Premium 30 ngay", created.Query["vnp_OrderInfo"]);
        Assert.Equal("http://localhost:50808/payment/vnpay-return", created.Query["vnp_ReturnUrl"]);
        Assert.Equal("20261203190000", created.Query["vnp_CreateDate"]); // 12:00 UTC = 19:00 Vietnam
        Assert.Equal("20261203191500", created.Query["vnp_ExpireDate"]);
        Assert.True(VnPaySigner.Verify(created.Query, HashSecret));
        Assert.DoesNotContain(HashSecret, created.Url);

        var row = await WithDbAsync(db => db.PaymentTransactions.AsNoTracking().SingleAsync(p => p.TransactionId == created.TransactionId));
        Assert.Equal(owner.UserId, row.UserId);
        Assert.Equal(PaymentStatus.Pending, row.Status);
        Assert.Equal(99000m, row.Amount);
        Assert.Equal("VNPay", row.PaymentMethod);
        Assert.Equal(created.Query["vnp_TxnRef"], row.TransactionCode);
        Assert.Equal(PremiumPlanId, row.PlanId);
    }

    [Fact]
    public async Task Given_InvalidCreateRequests_When_CreatePayment_Then_RejectedWithoutPendingRow()
    {
        var (_, owner) = await NewOwnerAsync();
        var (_, beneficiary) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId }, beneficiary)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/api/v1/me/subscription", beneficiary)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/api/v1/payments", beneficiary)).StatusCode);
        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = FreePlanId }, owner), 422, "PLAN_NOT_PURCHASABLE");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = 9999 }, owner), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = 0 }, owner), 400, "VALIDATION_FAILED");

        Assert.Equal(0, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));
    }

    [Fact]
    public async Task Given_InactivePlan_When_CreatePayment_Then_NotPurchasable()
    {
        var (_, owner) = await NewOwnerAsync();
        await WithDbAsync(async db =>
        {
            var plan = await db.SubscriptionPlans.SingleAsync(p => p.PlanId == PremiumPlanId);
            plan.IsActive = false;
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId }, owner), 422, "PLAN_NOT_PURCHASABLE");
        var plans = await JsonAsync(await GetAsync("/api/v1/subscription-plans", owner));
        Assert.Equal(["Free"], plans.EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList());
    }

    [Fact]
    public async Task Given_AuthenticatedUser_When_ListPlans_Then_FreeAndPremiumWithLimits()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/subscription-plans")).StatusCode);

        var (_, token) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);
        var plans = (await JsonAsync(await GetAsync("/api/v1/subscription-plans", token))).EnumerateArray().ToList();

        Assert.Equal(2, plans.Count);
        Assert.Equal("Free", plans[0].GetProperty("name").GetString());
        Assert.Equal(1, plans[0].GetProperty("maxVaults").GetInt32());
        Assert.Equal(52_428_800L, plans[0].GetProperty("maxStorageBytes").GetInt64());
        Assert.Equal(0m, plans[0].GetProperty("price").GetDecimal());
        Assert.Equal("Premium", plans[1].GetProperty("name").GetString());
        Assert.Equal(10, plans[1].GetProperty("maxVaults").GetInt32());
        Assert.Equal(2_147_483_648L, plans[1].GetProperty("maxStorageBytes").GetInt64());
        Assert.Equal(99000m, plans[1].GetProperty("price").GetDecimal());
        Assert.Equal(30, plans[1].GetProperty("durationDays").GetInt32());
    }

    [Fact]
    public async Task Given_SuccessIpn_When_SentTwice_Then_PremiumOnceAndSecondAnswers02()
    {
        var (owner, token) = await NewOwnerAsync();
        var free = await JsonAsync(await GetAsync("/api/v1/me/subscription", token));
        Assert.True(free.GetProperty("isFree").GetBoolean());
        Assert.Equal("Free", free.GetProperty("planName").GetString());
        Assert.Equal(1, free.GetProperty("maxVaults").GetInt32());
        Assert.Equal(JsonValueKind.Null, free.GetProperty("endDate").ValueKind);

        var created = await CreatePaymentAsync(token);
        var ipn = $"/api/v1/payments/vnpay/ipn?{SignedResult(created.Query["vnp_TxnRef"], 99000)}";

        var first = await GetAsync(ipn); // anonymous: the signature is the authentication
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("{\"RspCode\":\"00\",\"Message\":\"Confirm Success\"}", await first.Content.ReadAsStringAsync());

        var second = await GetAsync(ipn);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("{\"RspCode\":\"02\",\"Message\":\"Order already confirmed\"}", await second.Content.ReadAsStringAsync());

        var premium = await JsonAsync(await GetAsync("/api/v1/me/subscription", token));
        Assert.False(premium.GetProperty("isFree").GetBoolean());
        Assert.Equal("Premium", premium.GetProperty("planName").GetString());
        Assert.Equal(10, premium.GetProperty("maxVaults").GetInt32());
        Assert.Equal(Time.GetUtcNow().UtcDateTime.AddDays(30), premium.GetProperty("endDate").GetDateTime().ToUniversalTime());

        await WithDbAsync(async db =>
        {
            var row = await db.PaymentTransactions.AsNoTracking().SingleAsync(p => p.TransactionId == created.TransactionId);
            Assert.Equal(PaymentStatus.Success, row.Status);
            Assert.Equal("14123456", row.ProviderTransactionNo);
            Assert.Equal("00", row.ProviderResponseCode);
            Assert.NotNull(row.PaidAt);
            Assert.NotNull(row.SubscriptionId);
            Assert.Equal(1, await db.UserSubscriptions.CountAsync(s => s.UserId == owner.UserId));
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == "Payment.Succeeded" && a.UserId == owner.UserId));
        });
    }

    [Fact]
    public async Task Given_BadIpn_When_Sent_Then_VnPayCodesAndNothingChanges()
    {
        var (owner, token) = await NewOwnerAsync();
        var created = await CreatePaymentAsync(token);
        var txnRef = created.Query["vnp_TxnRef"];

        async Task<string> IpnAsync(string query)
        {
            var response = await GetAsync($"/api/v1/payments/vnpay/ipn?{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        // Tampered after signing, wrong secret, no signature at all.
        Assert.Equal("{\"RspCode\":\"97\",\"Message\":\"Invalid signature\"}",
            await IpnAsync(SignedResult(txnRef, 99000).Replace("vnp_Amount=9900000", "vnp_Amount=100")));
        Assert.Equal("{\"RspCode\":\"97\",\"Message\":\"Invalid signature\"}",
            await IpnAsync(SignedResult(txnRef, 99000, secret: "someone-elses-secret")));
        Assert.Equal("{\"RspCode\":\"97\",\"Message\":\"Invalid signature\"}", await IpnAsync($"vnp_TxnRef={txnRef}&vnp_ResponseCode=00"));
        // Correctly signed but unknown order / wrong amount.
        Assert.Equal("{\"RspCode\":\"01\",\"Message\":\"Order not found\"}", await IpnAsync(SignedResult("DOES-NOT-EXIST", 99000)));
        Assert.Equal("{\"RspCode\":\"04\",\"Message\":\"Invalid amount\"}", await IpnAsync(SignedResult(txnRef, 1000)));

        Assert.Equal(PaymentStatus.Pending, await WithDbAsync(async db => (await db.PaymentTransactions.AsNoTracking().SingleAsync()).Status));
        Assert.True((await JsonAsync(await GetAsync("/api/v1/me/subscription", token))).GetProperty("isFree").GetBoolean());
        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync(s => s.UserId == owner.UserId)));
    }

    [Fact]
    public async Task Given_FailedOrCancelledIpn_When_Sent_Then_FailedAndStillFree()
    {
        var (_, token) = await NewOwnerAsync();
        var created = await CreatePaymentAsync(token);
        var txnRef = created.Query["vnp_TxnRef"];

        var first = await GetAsync($"/api/v1/payments/vnpay/ipn?{SignedResult(txnRef, 99000, responseCode: "24", transactionStatus: "02")}");
        Assert.Equal("{\"RspCode\":\"00\",\"Message\":\"Confirm Success\"}", await first.Content.ReadAsStringAsync());
        // A late "success" for an already failed order must not activate anything.
        var late = await GetAsync($"/api/v1/payments/vnpay/ipn?{SignedResult(txnRef, 99000)}");
        Assert.Equal("{\"RspCode\":\"02\",\"Message\":\"Order already confirmed\"}", await late.Content.ReadAsStringAsync());

        Assert.Equal(PaymentStatus.Failed, await WithDbAsync(async db => (await db.PaymentTransactions.AsNoTracking().SingleAsync()).Status));
        Assert.True((await JsonAsync(await GetAsync("/api/v1/me/subscription", token))).GetProperty("isFree").GetBoolean());
    }

    [Fact]
    public async Task Given_PaymentOfAnotherOwner_When_Return_Then_404ForThemAndResultForTheOwner()
    {
        var (_, tokenA) = await NewOwnerAsync();
        var (_, tokenB) = await NewOwnerAsync();
        var created = await CreatePaymentAsync(tokenA);
        var query = SignedResult(created.Query["vnp_TxnRef"], 99000);

        await AssertProblemAsync(await GetAsync($"/api/v1/payments/vnpay/return?{query}", tokenB), 404, "NOT_FOUND");
        Assert.Equal(PaymentStatus.Pending, await WithDbAsync(async db => (await db.PaymentTransactions.AsNoTracking().SingleAsync()).Status));
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync($"/api/v1/payments/vnpay/return?{query}")).StatusCode);

        var ok = await GetAsync($"/api/v1/payments/vnpay/return?{query}", tokenA);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var result = await JsonAsync(ok);
        Assert.Equal(created.TransactionId, result.GetProperty("transactionId").GetInt64());
        Assert.Equal("Success", result.GetProperty("status").GetString());
        Assert.Equal("Premium", result.GetProperty("planName").GetString());
        Assert.Equal(99000m, result.GetProperty("amount").GetDecimal());
        Assert.Equal("00", result.GetProperty("responseCode").GetString());
        Assert.NotEqual(JsonValueKind.Null, result.GetProperty("paidAt").ValueKind);

        // Idempotent: a reload of the result page, then the late IPN, change nothing.
        var again = await JsonAsync(await GetAsync($"/api/v1/payments/vnpay/return?{query}", tokenA));
        Assert.Equal("Success", again.GetProperty("status").GetString());
        var ipn = await GetAsync($"/api/v1/payments/vnpay/ipn?{query}");
        Assert.Equal("{\"RspCode\":\"02\",\"Message\":\"Order already confirmed\"}", await ipn.Content.ReadAsStringAsync());
        Assert.Equal(1, await WithDbAsync(db => db.UserSubscriptions.CountAsync()));
    }

    [Fact]
    public async Task Given_InvalidReturn_When_Confirm_Then_400()
    {
        var (_, token) = await NewOwnerAsync();
        var created = await CreatePaymentAsync(token);
        var txnRef = created.Query["vnp_TxnRef"];

        await AssertProblemAsync(await GetAsync($"/api/v1/payments/vnpay/return?{SignedResult(txnRef, 99000, secret: "wrong")}", token), 400, "INVALID_PAYMENT_SIGNATURE");
        await AssertProblemAsync(await GetAsync("/api/v1/payments/vnpay/return", token), 400, "INVALID_PAYMENT_SIGNATURE");
        await AssertProblemAsync(await GetAsync($"/api/v1/payments/vnpay/return?{SignedResult(txnRef, 5)}", token), 400, "INVALID_PAYMENT_AMOUNT");
        Assert.Equal(PaymentStatus.Pending, await WithDbAsync(async db => (await db.PaymentTransactions.AsNoTracking().SingleAsync()).Status));

        var cancelled = await JsonAsync(await GetAsync($"/api/v1/payments/vnpay/return?{SignedResult(txnRef, 99000, "24", "02")}", token));
        Assert.Equal("Failed", cancelled.GetProperty("status").GetString());
        Assert.Equal("24", cancelled.GetProperty("responseCode").GetString());
        Assert.Contains("cancelled", cancelled.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Given_ActivePremium_When_BuyAgain_Then_EndDateExtendedFromCurrentEnd()
    {
        var (owner, token) = await NewOwnerAsync();
        await GrantPremiumAsync(owner.UserId, TimeSpan.FromDays(10));
        var currentEnd = Time.GetUtcNow().UtcDateTime.AddDays(10);

        var created = await CreatePaymentAsync(token);
        await GetAsync($"/api/v1/payments/vnpay/ipn?{SignedResult(created.Query["vnp_TxnRef"], 99000)}");

        await WithDbAsync(async db =>
        {
            var subscription = await db.UserSubscriptions.AsNoTracking().SingleAsync(s => s.UserId == owner.UserId);
            Assert.Equal(currentEnd.AddDays(30), subscription.EndDate);
            Assert.Equal(subscription.SubscriptionId, (await db.PaymentTransactions.AsNoTracking().SingleAsync()).SubscriptionId);
        });
    }

    [Fact]
    public async Task Given_ExpiredPremium_When_ReadSubscription_Then_BackToFree()
    {
        var (owner, token) = await NewOwnerAsync();
        await GrantPremiumAsync(owner.UserId, TimeSpan.FromDays(10));
        Assert.False((await JsonAsync(await GetAsync("/api/v1/me/subscription", token))).GetProperty("isFree").GetBoolean());

        Time.Advance(TimeSpan.FromDays(11)); // evaluated on read, no job involved
        // (the access token lives 15 minutes, so sign in again at the new time)
        var fresh = await LoginTokenAsync((await WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.UserId == owner.UserId))).Email);
        Assert.True((await JsonAsync(await GetAsync("/api/v1/me/subscription", fresh))).GetProperty("isFree").GetBoolean());
    }

    [Fact]
    public async Task Given_Payments_When_List_Then_OnlyOwnNewestFirstPaged()
    {
        var (_, tokenA) = await NewOwnerAsync();
        var (_, tokenB) = await NewOwnerAsync();
        var first = await CreatePaymentAsync(tokenA);
        Time.Advance(TimeSpan.FromMinutes(1));
        var second = await CreatePaymentAsync(tokenA);
        await CreatePaymentAsync(tokenB);

        var page = await JsonAsync(await GetAsync("/api/v1/payments?page=1&pageSize=1", tokenA));
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Single(items);
        Assert.Equal(second.TransactionId, items[0].GetProperty("transactionId").GetInt64());
        Assert.Equal("Pending", items[0].GetProperty("status").GetString());
        Assert.Equal("Premium", items[0].GetProperty("planName").GetString());
        Assert.DoesNotContain("vnp_SecureHash", page.GetRawText());

        var all = await JsonAsync(await GetAsync("/api/v1/payments", tokenA));
        Assert.Equal([second.TransactionId, first.TransactionId], all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("transactionId").GetInt64()).ToList());
        await AssertProblemAsync(await GetAsync("/api/v1/payments?page=0", tokenA), 400, "VALIDATION_FAILED");
    }

    [Fact]
    public async Task Given_FreeOwner_When_CreateSecondVault_Then_LimitReachedButPremiumCan()
    {
        var (owner, token) = await NewOwnerAsync();

        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "First" }, token)).StatusCode);
        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "Second" }, token), 422, "PLAN_VAULT_LIMIT_REACHED");

        var usage = await JsonAsync(await GetAsync("/api/v1/me/subscription", token));
        Assert.Equal(1, usage.GetProperty("usage").GetProperty("vaultCount").GetInt32());

        await GrantPremiumAsync(owner.UserId);
        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "Second" }, token)).StatusCode);
    }

    [Fact]
    public async Task Given_DeletedVault_When_FreeOwnerCreates_Then_SlotIsFreeAgain()
    {
        var (_, token) = await NewOwnerAsync();
        var created = await JsonAsync(await PostJsonAsync("/api/v1/vaults", new { name = "First" }, token));
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"/api/v1/vaults/{created.GetProperty("id").GetInt32()}", token)).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "Again" }, token)).StatusCode);
    }

    [Fact]
    public async Task Given_OwnerOverFreeLimit_When_ReadVaults_Then_ExistingVaultsStayVisible()
    {
        var (owner, token) = await NewOwnerAsync();
        await SeedVaultAsync(owner.UserId, "One", []);
        await SeedVaultAsync(owner.UserId, "Two", []);

        var list = await JsonAsync(await GetAsync("/api/v1/vaults", token));
        Assert.Equal(2, list.GetProperty("totalCount").GetInt32());
        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "Three" }, token), 422, "PLAN_VAULT_LIMIT_REACHED");
    }

    [Fact]
    public async Task Given_FreeStorageNearlyUsed_When_Upload_Then_LimitReachedButPremiumCan()
    {
        var (owner, token) = await NewOwnerAsync();
        var vault = await SeedVaultAsync(owner.UserId, "Docs", []);
        var assetId = await WithDbAsync(async db =>
        {
            var asset = await db.DigitalAssets.AsNoTracking().SingleAsync(a => a.VaultId == vault.VaultId);
            db.AssetDocuments.Add(new AssetDocument
            {
                AssetId = asset.AssetId,
                FileName = "big.pdf",
                DocumentType = AssetDocumentType.Will,
                FileType = "application/pdf",
                StoragePath = Guid.NewGuid().ToString("N"),
                Sha256 = new string('a', 64),
                SizeBytes = 52_428_800L - 10, // 10 bytes left on the Free plan
                UploadedBy = owner.UserId,
                Status = AssetDocumentStatus.Active,
                UploadedAt = Time.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
            return asset.AssetId;
        });
        var path = $"/api/v1/vaults/{vault.VaultId}/assets/{assetId}/documents";
        var fields = new Dictionary<string, string> { ["documentType"] = "Will" };

        var blocked = await PostMultipartFileAsync(path, CreateSamplePdfBytes("limit"), "a.pdf", "application/pdf", token, fields);
        await AssertProblemAsync(blocked, 422, "PLAN_STORAGE_LIMIT_REACHED");

        var usage = await JsonAsync(await GetAsync("/api/v1/me/subscription", token));
        Assert.Equal(52_428_800L - 10, usage.GetProperty("usage").GetProperty("storageUsedBytes").GetInt64());

        await GrantPremiumAsync(owner.UserId);
        var allowed = await PostMultipartFileAsync(path, CreateSamplePdfBytes("limit"), "a.pdf", "application/pdf", token, fields);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
    }
}

/// <summary>Without VnPay credentials the app still runs; only creating a payment answers 503.</summary>
public sealed class VnPayNotConfiguredTests : HandoverIntegrationTestBase
{
    [Fact]
    public async Task Given_NoVnPayCredentials_When_CreateOrConfirm_Then_503AndIpnRejects()
    {
        var (_, token) = await SeedAndLoginAsync("Pay Owner", "payowner", RoleNames.Owner);

        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = 2 }, token), 503, "PAYMENT_NOT_CONFIGURED");
        await AssertProblemAsync(await GetAsync("/api/v1/payments/vnpay/return?vnp_TxnRef=x&vnp_SecureHash=y", token), 503, "PAYMENT_NOT_CONFIGURED");
        var ipn = await GetAsync("/api/v1/payments/vnpay/ipn?vnp_TxnRef=x&vnp_SecureHash=y");
        Assert.Equal("{\"RspCode\":\"97\",\"Message\":\"Invalid signature\"}", await ipn.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me/subscription", token)).StatusCode);
    }
}
