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

/// <summary>
/// Risk-focused VNPay/subscription tests (authorization, IPN robustness, concurrency, plan limits) that complement
/// <see cref="VnPayIntegrationTests"/>.
/// </summary>
public sealed class VnPayRiskIntegrationTests : HandoverIntegrationTestBase
{
    private const string HashSecret = "test-vnpay-hash-secret-0123456789";
    private const string TmnCode = "TESTTMN1";
    private const int FreePlanId = 1;
    private const int PremiumPlanId = 2;
    private const long FreeStorage = 52_428_800L;

    private const string Ok00 = "{\"RspCode\":\"00\",\"Message\":\"Confirm Success\"}";
    private const string Code01 = "{\"RspCode\":\"01\",\"Message\":\"Order not found\"}";
    private const string Code02 = "{\"RspCode\":\"02\",\"Message\":\"Order already confirmed\"}";
    private const string Code04 = "{\"RspCode\":\"04\",\"Message\":\"Invalid amount\"}";
    private const string Code97 = "{\"RspCode\":\"97\",\"Message\":\"Invalid signature\"}";

    protected override IDictionary<string, string?>? ExtraConfigOverrides => new Dictionary<string, string?>
    {
        ["VnPay:TmnCode"] = TmnCode,
        ["VnPay:HashSecret"] = HashSecret,
    };

    private Task<(User User, string Token)> NewOwnerAsync() => SeedAndLoginAsync("Pay Owner", "payowner", RoleNames.Owner);

    private async Task<(long TransactionId, string TxnRef)> CreateAsync(string token, int planId = PremiumPlanId)
    {
        var response = await PostJsonAsync("/api/v1/payments/vnpay", new { planId }, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var parsed = HttpUtility.ParseQueryString(new Uri(body.GetProperty("paymentUrl").GetString()!).Query);
        return (body.GetProperty("transactionId").GetInt64(), parsed["vnp_TxnRef"]!);
    }

    private static string Signed(string txnRef, long amountVnd, string responseCode = "00", string transactionStatus = "00", string? secret = null)
        => VnPaySigner.BuildQuery(new Dictionary<string, string>
        {
            ["vnp_TmnCode"] = TmnCode,
            ["vnp_Amount"] = (amountVnd * 100).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["vnp_TxnRef"] = txnRef,
            ["vnp_TransactionNo"] = "14123456",
            ["vnp_ResponseCode"] = responseCode,
            ["vnp_TransactionStatus"] = transactionStatus,
        }, secret ?? HashSecret);

    private async Task<string> IpnAsync(string query)
    {
        var response = await GetAsync($"/api/v1/payments/vnpay/ipn?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task GrantAsync(int userId, TimeSpan remaining, int planId = PremiumPlanId)
    {
        var now = Time.GetUtcNow().UtcDateTime;
        await WithDbAsync(async db =>
        {
            db.UserSubscriptions.Add(new UserSubscription
            {
                UserId = userId,
                PlanId = planId,
                StartDate = now.AddDays(-1),
                EndDate = now + remaining,
                Status = UserSubscriptionStatus.Active,
            });
            await db.SaveChangesAsync();
        });
    }

    private async Task<PaymentTransaction> OnlyPaymentAsync()
        => await WithDbAsync(db => db.PaymentTransactions.AsNoTracking().SingleAsync());

    // ---------- authorization ----------

    [Theory]
    [InlineData(RoleNames.Executor)]
    [InlineData(RoleNames.LegalVerifier)]
    [InlineData(RoleNames.Beneficiary)]
    [InlineData(RoleNames.Admin)]
    public async Task Given_NonOwnerRole_When_CallingPaymentEndpoints_Then_403AndNothingCreated(string role)
    {
        var (_, token) = await SeedAndLoginAsync("Other", "other", role);

        Assert.Equal(HttpStatusCode.Forbidden, (await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId }, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/api/v1/payments", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync($"/api/v1/payments/vnpay/return?{Signed("x", 99000)}", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/api/v1/me/subscription", token)).StatusCode);
        // Plans are visible to any signed-in user.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/subscription-plans", token)).StatusCode);

        Assert.Equal(0, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));
    }

    [Fact]
    public async Task Given_Anonymous_When_CallingOwnerEndpoints_Then_401ButIpnIsReachable()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/payments")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/payments/vnpay/return")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/me/subscription")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/subscription-plans")).StatusCode);
        Assert.Equal(Code97, await IpnAsync(string.Empty));
    }

    [Fact]
    public async Task Given_TwoOwners_When_ListHistory_Then_EachSeesOnlyOwnRows()
    {
        var (_, tokenA) = await NewOwnerAsync();
        var (_, tokenB) = await NewOwnerAsync();
        var a = await CreateAsync(tokenA);
        var b = await CreateAsync(tokenB);

        var listA = await JsonAsync(await GetAsync("/api/v1/payments", tokenA));
        var listB = await JsonAsync(await GetAsync("/api/v1/payments", tokenB));

        Assert.Equal([a.TransactionId], listA.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("transactionId").GetInt64()));
        Assert.Equal([b.TransactionId], listB.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("transactionId").GetInt64()));
        Assert.DoesNotContain(a.TxnRef, listB.GetRawText());
    }

    [Fact]
    public async Task Given_ValidSignedReturnOfAnotherOwner_When_FailedResult_Then_404AndStatusStaysPending()
    {
        var (_, tokenA) = await NewOwnerAsync();
        var (ownerB, tokenB) = await NewOwnerAsync();
        var a = await CreateAsync(tokenA);

        await AssertProblemAsync(await GetAsync($"/api/v1/payments/vnpay/return?{Signed(a.TxnRef, 99000, "24", "02")}", tokenB), 404, "NOT_FOUND");

        var row = await OnlyPaymentAsync();
        Assert.Equal(PaymentStatus.Pending, row.Status);
        Assert.Null(row.ProviderResponseCode);
        Assert.Equal(0, await WithDbAsync(db => db.AuditLogs.CountAsync(x => x.Action == "Payment.Failed" || x.Action == "Payment.Succeeded")));
        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync(s => s.UserId == ownerB.UserId)));
    }

    // ---------- IPN robustness ----------

    [Fact]
    public async Task Given_MalformedIpn_When_Sent_Then_ExactCodesAndNoStateChange()
    {
        var (owner, token) = await NewOwnerAsync();
        var created = await CreateAsync(token);
        var txnRef = created.TxnRef;

        Assert.Equal(Code97, await IpnAsync(string.Empty)); // no params at all
        Assert.Equal(Code97, await IpnAsync("vnp_SecureHash=")); // empty hash
        Assert.Equal(Code97, await IpnAsync($"vnp_TxnRef={txnRef}&vnp_Amount=9900000&vnp_ResponseCode=00&vnp_TransactionStatus=00")); // missing hash
        // Tampered response code with the hash of the original (success) message.
        Assert.Equal(Code97, await IpnAsync(Signed(txnRef, 99000, "24", "02").Replace("vnp_ResponseCode=24", "vnp_ResponseCode=00").Replace("vnp_TransactionStatus=02", "vnp_TransactionStatus=00")));
        Assert.Equal(Code97, await IpnAsync(Signed(txnRef, 99000).Replace("vnp_ResponseCode=00", "vnp_ResponseCode=24")));
        // Correctly signed: unknown ref, no ref, no amount, wrong amount.
        Assert.Equal(Code01, await IpnAsync(Signed("DV-UNKNOWN", 99000)));
        Assert.Equal(Code01, await IpnAsync(VnPaySigner.BuildQuery(new Dictionary<string, string> { ["vnp_ResponseCode"] = "00", ["vnp_Amount"] = "9900000" }, HashSecret)));
        Assert.Equal(Code04, await IpnAsync(VnPaySigner.BuildQuery(new Dictionary<string, string> { ["vnp_TxnRef"] = txnRef, ["vnp_ResponseCode"] = "00", ["vnp_TransactionStatus"] = "00" }, HashSecret)));
        Assert.Equal(Code04, await IpnAsync(Signed(txnRef, 99001)));
        Assert.Equal(Code04, await IpnAsync(VnPaySigner.BuildQuery(new Dictionary<string, string> { ["vnp_TxnRef"] = txnRef, ["vnp_Amount"] = "abc", ["vnp_ResponseCode"] = "00" }, HashSecret)));
        Assert.Equal(Code04, await IpnAsync(VnPaySigner.BuildQuery(new Dictionary<string, string> { ["vnp_TxnRef"] = txnRef, ["vnp_Amount"] = "-9900000", ["vnp_ResponseCode"] = "00" }, HashSecret)));

        var row = await OnlyPaymentAsync();
        Assert.Equal(PaymentStatus.Pending, row.Status);
        Assert.Null(row.ProviderResponseCode);
        Assert.Null(row.ProviderTransactionNo);
        Assert.Null(row.PaidAt);
        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync(s => s.UserId == owner.UserId)));
        Assert.Equal(0, await WithDbAsync(db => db.AuditLogs.CountAsync(x => x.Action == "Payment.Failed" || x.Action == "Payment.Succeeded")));
    }

    [Fact]
    public async Task Given_SignedIpnWithHashTypeAndUppercaseHash_When_Sent_Then_Accepted()
    {
        var (_, token) = await NewOwnerAsync();
        var created = await CreateAsync(token);
        var signed = Signed(created.TxnRef, 99000);
        var hash = signed[(signed.IndexOf("vnp_SecureHash=", StringComparison.Ordinal) + "vnp_SecureHash=".Length)..];
        var withType = signed.Replace(hash, hash.ToUpperInvariant()) + "&vnp_SecureHashType=HmacSHA512";

        Assert.Equal(Ok00, await IpnAsync(withType));
        Assert.Equal(PaymentStatus.Success, (await OnlyPaymentAsync()).Status);
    }

    [Fact]
    public async Task Given_ResponseCode00ButTransactionStatusNot00_When_Ipn_Then_Failed()
    {
        var (owner, token) = await NewOwnerAsync();
        var created = await CreateAsync(token);

        Assert.Equal(Ok00, await IpnAsync(Signed(created.TxnRef, 99000, "00", "01")));

        Assert.Equal(PaymentStatus.Failed, (await OnlyPaymentAsync()).Status);
        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync(s => s.UserId == owner.UserId)));
    }

    [Fact]
    public async Task Given_FailedIpn_When_DuplicateIpnAndFailedAudit_Then_SecondAnswers02AndOneFailedAudit()
    {
        var (owner, token) = await NewOwnerAsync();
        var created = await CreateAsync(token);
        var failed = Signed(created.TxnRef, 99000, "24", "02");

        Assert.Equal(Ok00, await IpnAsync(failed));
        Assert.Equal(Code02, await IpnAsync(failed));

        Assert.Equal(1, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Payment.Failed" && a.UserId == owner.UserId)));
        Assert.Equal(0, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Payment.Succeeded")));
        Assert.Equal("24", (await OnlyPaymentAsync()).ProviderResponseCode);
    }

    [Fact]
    public async Task Given_ReturnAlreadyFinalized_When_Ipn_Then_02AndSingleSubscriptionAndAudit()
    {
        var (owner, token) = await NewOwnerAsync();
        var created = await CreateAsync(token);
        var query = Signed(created.TxnRef, 99000);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"/api/v1/payments/vnpay/return?{query}", token)).StatusCode);
        Assert.Equal(Code02, await IpnAsync(query));

        Assert.Equal(1, await WithDbAsync(db => db.UserSubscriptions.CountAsync(s => s.UserId == owner.UserId)));
        Assert.Equal(1, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Payment.Succeeded")));
    }

    [Fact]
    public async Task Given_ParallelIpnAndReturnCalls_When_FinalizingSamePayment_Then_ExactlyOneExtensionAndOneSuccessAudit()
    {
        var (owner, token) = await NewOwnerAsync();
        await GrantAsync(owner.UserId, TimeSpan.FromDays(10));
        var currentEnd = Time.GetUtcNow().UtcDateTime.AddDays(10);

        for (var round = 0; round < 3; round++)
        {
            var created = await CreateAsync(token);
            var query = Signed(created.TxnRef, 99000);

            var calls = await Task.WhenAll(
                GetAsync($"/api/v1/payments/vnpay/ipn?{query}"),
                GetAsync($"/api/v1/payments/vnpay/ipn?{query}"),
                GetAsync($"/api/v1/payments/vnpay/return?{query}", token),
                GetAsync($"/api/v1/payments/vnpay/return?{query}", token));

            foreach (var call in calls)
            {
                Assert.Equal(HttpStatusCode.OK, call.StatusCode);
            }

            var ipnBodies = new[] { await calls[0].Content.ReadAsStringAsync(), await calls[1].Content.ReadAsStringAsync() };
            Assert.All(ipnBodies, b => Assert.True(b is Ok00 or Code02, $"Unexpected IPN answer: {b}"));
            foreach (var ret in calls.Skip(2))
            {
                Assert.Equal("Success", (await JsonAsync(ret)).GetProperty("status").GetString());
            }
        }

        await WithDbAsync(async db =>
        {
            var subs = await db.UserSubscriptions.AsNoTracking().Where(s => s.UserId == owner.UserId).ToListAsync();
            var sub = Assert.Single(subs);
            Assert.Equal(currentEnd.AddDays(90), sub.EndDate); // 3 payments => 3 extensions, never 4+ for the 12 calls
            Assert.Equal(3, await db.AuditLogs.CountAsync(a => a.Action == "Payment.Succeeded" && a.UserId == owner.UserId));
            Assert.Equal(3, await db.PaymentTransactions.CountAsync(p => p.Status == PaymentStatus.Success));
        });
    }

    // ---------- create payment / amount ----------

    [Fact]
    public async Task Given_ClientSuppliedAmountAndUser_When_CreatePayment_Then_AmountFromPlanAndPayerFromToken()
    {
        var (owner, token) = await NewOwnerAsync();
        var (other, _) = await NewOwnerAsync();

        var response = await PostJsonAsync("/api/v1/payments/vnpay", new { planId = PremiumPlanId, amount = 1, price = 1, userId = other.UserId }, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(99000m, body.GetProperty("amount").GetDecimal());

        var row = await OnlyPaymentAsync();
        Assert.Equal(99000m, row.Amount);
        Assert.Equal(owner.UserId, row.UserId);
        Assert.Contains("vnp_Amount=9900000", body.GetProperty("paymentUrl").GetString());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task Given_NonPositivePlanId_When_CreatePayment_Then_400(int planId)
    {
        var (_, token) = await NewOwnerAsync();
        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId }, token), 400, "VALIDATION_FAILED");
        Assert.Equal(0, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));
    }

    [Fact]
    public async Task Given_FreePlanAndInactivePremium_When_CreatePayment_Then_Rejected422NoRow()
    {
        var (_, token) = await NewOwnerAsync();
        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = FreePlanId }, token), 422, "PLAN_NOT_PURCHASABLE");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = int.MaxValue }, token), 404, "NOT_FOUND");
        Assert.Equal(0, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));
    }

    // ---------- return ----------

    [Fact]
    public async Task Given_UserCancelledReturn_When_Confirm_Then_FailedNoSubscriptionAndFailedAudit()
    {
        var (owner, token) = await NewOwnerAsync();
        var created = await CreateAsync(token);

        var result = await JsonAsync(await GetAsync($"/api/v1/payments/vnpay/return?{Signed(created.TxnRef, 99000, "24", "02")}", token));
        Assert.Equal("Failed", result.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("paidAt").ValueKind);

        var row = await OnlyPaymentAsync();
        Assert.Equal(PaymentStatus.Failed, row.Status);
        Assert.Null(row.SubscriptionId);
        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync(s => s.UserId == owner.UserId)));
        Assert.Equal(1, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Payment.Failed" && a.UserId == owner.UserId)));

        // A later "success" replay does not revive it and returns the stored Failed result.
        var replay = await JsonAsync(await GetAsync($"/api/v1/payments/vnpay/return?{Signed(created.TxnRef, 99000)}", token));
        Assert.Equal("Failed", replay.GetProperty("status").GetString());
        Assert.Equal(0, await WithDbAsync(db => db.UserSubscriptions.CountAsync()));
    }

    // ---------- subscription math & expiry ----------

    [Fact]
    public async Task Given_ExpiredPremium_When_BuyAgain_Then_NewSubscriptionStartsNowAndOldIsNotExtended()
    {
        var (owner, token) = await NewOwnerAsync();
        await GrantAsync(owner.UserId, TimeSpan.FromDays(-2)); // ended two days ago
        var created = await CreateAsync(token);

        Assert.Equal(Ok00, await IpnAsync(Signed(created.TxnRef, 99000)));

        var now = Time.GetUtcNow().UtcDateTime;
        await WithDbAsync(async db =>
        {
            var subs = await db.UserSubscriptions.AsNoTracking().Where(s => s.UserId == owner.UserId).OrderBy(s => s.SubscriptionId).ToListAsync();
            Assert.Equal(2, subs.Count);
            Assert.Equal(now.AddDays(-2), subs[0].EndDate); // untouched
            Assert.Equal(now, subs[1].StartDate);
            Assert.Equal(now.AddDays(30), subs[1].EndDate);
            Assert.Equal(UserSubscriptionStatus.Active, subs[1].Status);
        });
        Assert.False((await JsonAsync(await GetAsync("/api/v1/me/subscription", token))).GetProperty("isFree").GetBoolean());
    }

    // ---------- limits ----------

    [Fact]
    public async Task Given_ClosedVault_When_FreeOwnerCreates_Then_ClosedNotCounted()
    {
        var (owner, token) = await NewOwnerAsync();
        await SeedVaultAsync(owner.UserId, "Old", [], VaultStatus.Closed);

        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "New" }, token)).StatusCode);
        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "Third" }, token), 422, "PLAN_VAULT_LIMIT_REACHED");
    }

    [Theory]
    [InlineData(VaultStatus.Draft)]
    [InlineData(VaultStatus.UnderHandover)]
    [InlineData(VaultStatus.Released)]
    public async Task Given_NonClosedVaultOfAnyStatus_When_FreeOwnerCreates_Then_Blocked(VaultStatus status)
    {
        var (owner, token) = await NewOwnerAsync();
        await SeedVaultAsync(owner.UserId, "Existing", [], status);

        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "New" }, token), 422, "PLAN_VAULT_LIMIT_REACHED");
    }

    [Fact]
    public async Task Given_OtherOwnersVaults_When_FreeOwnerCreates_Then_NotCounted()
    {
        var (other, _) = await NewOwnerAsync();
        var (_, token) = await NewOwnerAsync();
        await SeedVaultAsync(other.UserId, "Theirs", []);

        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "Mine" }, token)).StatusCode);
    }

    [Fact]
    public async Task Given_PremiumWith10Vaults_When_Create11th_Then_Blocked()
    {
        var (owner, token) = await NewOwnerAsync();
        await GrantAsync(owner.UserId, TimeSpan.FromDays(10));
        for (var i = 0; i < 9; i++)
        {
            await SeedVaultAsync(owner.UserId, $"V{i}", []);
        }

        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "Tenth" }, token)).StatusCode);
        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "Eleventh" }, token), 422, "PLAN_VAULT_LIMIT_REACHED");
    }

    [Fact]
    public async Task Given_PremiumExpired_When_CreateVault_Then_TreatedAsFree()
    {
        var (owner, token) = await NewOwnerAsync();
        await GrantAsync(owner.UserId, TimeSpan.FromDays(10));
        await SeedVaultAsync(owner.UserId, "One", []);
        await SeedVaultAsync(owner.UserId, "Two", []);
        Assert.Equal(HttpStatusCode.Created, (await PostJsonAsync("/api/v1/vaults", new { name = "Three" }, token)).StatusCode);

        Time.Advance(TimeSpan.FromDays(11));
        var fresh = await LoginTokenAsync((await WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.UserId == owner.UserId))).Email);

        await AssertProblemAsync(await PostJsonAsync("/api/v1/vaults", new { name = "Four" }, fresh), 422, "PLAN_VAULT_LIMIT_REACHED");
        var usage = await JsonAsync(await GetAsync("/api/v1/me/subscription", fresh));
        Assert.True(usage.GetProperty("isFree").GetBoolean());
        Assert.Equal(3, usage.GetProperty("usage").GetProperty("vaultCount").GetInt32()); // existing data stays visible
    }

    private async Task<(int VaultId, int AssetId, int OwnerId, string Token)> SeedUsedStorageAsync(long usedBytes)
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
                SizeBytes = usedBytes,
                UploadedBy = owner.UserId,
                Status = AssetDocumentStatus.Revoked, // revoked blobs still count towards the quota
                UploadedAt = Time.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
            return asset.AssetId;
        });
        return (vault.VaultId, assetId, owner.UserId, token);
    }

    private Task<HttpResponseMessage> UploadAsync(int vaultId, int assetId, string token, byte[] pdf)
        => PostMultipartFileAsync($"/api/v1/vaults/{vaultId}/assets/{assetId}/documents", pdf, "a.pdf", "application/pdf", token,
            new Dictionary<string, string> { ["documentType"] = "Will" });

    [Fact]
    public async Task Given_StorageExactlyFillsFreeLimit_When_Upload_Then_AllowedAndOneByteMoreIsBlocked()
    {
        var pdf = CreateSamplePdfBytes("boundary");
        var (vaultId, assetId, _, token) = await SeedUsedStorageAsync(FreeStorage - pdf.Length);

        // used + size == MaxStorageBytes is allowed (the check is "greater than").
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(vaultId, assetId, token, pdf)).StatusCode);

        // Now the quota is exactly full: any further byte is blocked.
        await AssertProblemAsync(await UploadAsync(vaultId, assetId, token, CreateSamplePdfBytes("boundary-2")), 422, "PLAN_STORAGE_LIMIT_REACHED");
    }

    [Fact]
    public async Task Given_StorageOneByteOverFreeLimit_When_Upload_Then_Blocked()
    {
        var pdf = CreateSamplePdfBytes("boundary");
        var (vaultId, assetId, _, token) = await SeedUsedStorageAsync(FreeStorage - pdf.Length + 1);

        await AssertProblemAsync(await UploadAsync(vaultId, assetId, token, pdf), 422, "PLAN_STORAGE_LIMIT_REACHED");
    }

    [Fact]
    public async Task Given_PremiumExpired_When_UploadOverFreeQuota_Then_Blocked()
    {
        var pdf = CreateSamplePdfBytes("expired");
        var (vaultId, assetId, ownerId, token) = await SeedUsedStorageAsync(FreeStorage); // over Free, fine for Premium
        await GrantAsync(ownerId, TimeSpan.FromDays(10));
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(vaultId, assetId, token, pdf)).StatusCode);

        Time.Advance(TimeSpan.FromDays(11));
        var fresh = await LoginTokenAsync((await WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.UserId == ownerId))).Email);
        await AssertProblemAsync(await UploadAsync(vaultId, assetId, fresh, CreateSamplePdfBytes("expired-2")), 422, "PLAN_STORAGE_LIMIT_REACHED");
    }

    // ---------- no leaks ----------

    [Fact]
    public async Task Given_ErrorResponses_When_Returned_Then_NoSecretOrSignedUrlLeaked()
    {
        var (_, token) = await NewOwnerAsync();
        var created = await CreateAsync(token);

        var bodies = new List<string>
        {
            await (await GetAsync($"/api/v1/payments/vnpay/return?{Signed(created.TxnRef, 99000, secret: "wrong")}", token)).Content.ReadAsStringAsync(),
            await (await GetAsync($"/api/v1/payments/vnpay/return?{Signed(created.TxnRef, 5)}", token)).Content.ReadAsStringAsync(),
            await (await GetAsync($"/api/v1/payments/vnpay/return?{Signed("nope", 99000)}", token)).Content.ReadAsStringAsync(),
            await (await PostJsonAsync("/api/v1/payments/vnpay", new { planId = FreePlanId }, token)).Content.ReadAsStringAsync(),
            await IpnAsync(Signed(created.TxnRef, 5)),
            await (await GetAsync("/api/v1/payments", token)).Content.ReadAsStringAsync(),
        };

        foreach (var body in bodies)
        {
            Assert.DoesNotContain(HashSecret, body);
            Assert.DoesNotContain("sandbox.vnpayment.vn", body);
            Assert.DoesNotContain("vnp_SecureHash=", body);
        }
    }

    [Fact]
    public async Task Given_IpnResponse_When_Read_Then_ExactlyRspCodeAndMessageProperties()
    {
        var response = await GetAsync($"/api/v1/payments/vnpay/ipn?{Signed("x", 1000)}");
        var json = await JsonAsync(response);

        Assert.Equal(["RspCode", "Message"], json.EnumerateObject().Select(p => p.Name).ToList());
    }
}

/// <summary>Whitespace-only credentials count as missing: the app runs but payment creation answers 503 without a row.</summary>
public sealed class VnPayMissingConfigRiskTests : HandoverIntegrationTestBase
{
    protected override IDictionary<string, string?>? ExtraConfigOverrides => new Dictionary<string, string?>
    {
        ["VnPay:TmnCode"] = "TESTTMN1",
        ["VnPay:HashSecret"] = "   ",
    };

    [Fact]
    public async Task Given_BlankHashSecret_When_CreateIpnReturn_Then_503AndIpnRejectsEvenWithAnyHash()
    {
        var (_, token) = await SeedAndLoginAsync("Pay Owner", "payowner", RoleNames.Owner);

        await AssertProblemAsync(await PostJsonAsync("/api/v1/payments/vnpay", new { planId = 2 }, token), 503, "PAYMENT_NOT_CONFIGURED");
        Assert.Equal(0, await WithDbAsync(db => db.PaymentTransactions.CountAsync()));

        // A hash computed with an empty/blank key must never be accepted.
        var forged = VnPaySigner.ComputeHash("vnp_TxnRef=x", "   ");
        var ipn = await GetAsync($"/api/v1/payments/vnpay/ipn?vnp_TxnRef=x&vnp_SecureHash={forged}");
        Assert.Equal("{\"RspCode\":\"97\",\"Message\":\"Invalid signature\"}", await ipn.Content.ReadAsStringAsync());
        await AssertProblemAsync(await GetAsync($"/api/v1/payments/vnpay/return?vnp_TxnRef=x&vnp_SecureHash={forged}", token), 503, "PAYMENT_NOT_CONFIGURED");
    }
}
