using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>Beneficiary side of the inheritance: designations, email step-up, grants, secret and document access.</summary>
public sealed class BeneficiaryAccessIntegrationTests : HandoverIntegrationTestBase
{
    private async Task<(User Owner, string OwnerToken, User Ben, string BenToken, User Other, string OtherToken, Vault Vault, int AssetId)> ArrangeAsync()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Nguyen Van An", "owner", RoleNames.Owner);
        var (ben, benToken) = await SeedAndLoginAsync("Hoang Gia Huy", "ben", RoleNames.Beneficiary);
        var (other, otherToken) = await SeedAndLoginAsync("Bui Thanh Thao", "other", RoleNames.Beneficiary);
        var vault = await SeedVaultAsync(owner.UserId, "An Primary Vault", [(ben.UserId, 100m)]);
        var assetId = await WithDbAsync(db => db.DigitalAssets.Where(a => a.VaultId == vault.VaultId).Select(a => a.AssetId).SingleAsync());
        return (owner, ownerToken, ben, benToken, other, otherToken, vault, assetId);
    }

    /// <summary>The state after legal approval and release: the beneficiary's assignment gets an In_Progress case.</summary>
    private async Task<int> SeedGrantAsync(Vault vault, int beneficiaryId)
    {
        return await WithDbAsync(async db =>
        {
            var request = new HandoverRequest
            {
                VaultId = vault.VaultId,
                CaseNumber = $"HC-{Guid.NewGuid():N}"[..20],
                RequestType = HandoverRequestType.ExecutorReport,
                Status = HandoverRequestStatus.In_Progress,
                InitiatedAt = Time.GetUtcNow().UtcDateTime,
            };
            db.HandoverRequests.Add(request);
            await db.SaveChangesAsync();
            var assignmentId = await db.BeneficiaryAssignments
                .Where(b => b.BeneficiaryId == beneficiaryId && b.Asset.VaultId == vault.VaultId)
                .Select(b => b.AssignmentId).SingleAsync();
            var grant = new HandoverCase
            {
                RequestId = request.RequestId,
                AssignmentId = assignmentId,
                Status = HandoverCaseStatus.In_Progress,
                GrantedAt = Time.GetUtcNow().UtcDateTime,
            };
            db.HandoverCases.Add(grant);
            await db.SaveChangesAsync();
            return grant.HandoverId;
        });
    }

    private async Task StepUpAsync(User user, string token)
    {
        var request = await PostJsonAsync("/api/v1/beneficiary/step-up/request", null, token);
        Assert.Equal(HttpStatusCode.OK, request.StatusCode);
        var challengeId = (await JsonAsync(request)).GetProperty("challengeId").GetInt32();
        var verify = await PostJsonAsync("/api/v1/beneficiary/step-up/verify",
            new { challengeId, code = Mail.LastCodeFor(user.Email) }, token);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        Assert.True((await JsonAsync(verify)).TryGetProperty("validUntil", out _));
    }

    [Fact]
    public async Task Given_Designation_When_ListDesignations_Then_ShowsVaultWithoutAssetsAndNothingForOthers()
    {
        var a = await ArrangeAsync();

        var mine = await GetAsync("/api/v1/beneficiary/designations", a.BenToken);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var items = await JsonAsync(mine);
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("An Primary Vault", items[0].GetProperty("vaultName").GetString());
        Assert.Equal("Nguyen Van An", items[0].GetProperty("ownerName").GetString());
        Assert.Equal("Active", items[0].GetProperty("status").GetString());
        Assert.False(items[0].TryGetProperty("assets", out _));
        Assert.DoesNotContain("Crypto", items.GetRawText());

        Assert.Equal(0, (await JsonAsync(await GetAsync("/api/v1/beneficiary/designations", a.OtherToken))).GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/api/v1/beneficiary/designations", a.OwnerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/beneficiary/designations")).StatusCode);
    }

    [Fact]
    public async Task Given_NoStepUp_When_ReadInheritance_Then_403StepUpRequired_AndWrongCodeIsInvalidOtp()
    {
        var a = await ArrangeAsync();
        var grantId = await SeedGrantAsync(a.Vault, a.Ben.UserId);

        await AssertProblemAsync(await GetAsync("/api/v1/beneficiary/inheritances", a.BenToken), 403, "STEP_UP_REQUIRED");
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}", a.BenToken), 403, "STEP_UP_REQUIRED");
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents", a.BenToken), 403, "STEP_UP_REQUIRED");

        var request = await PostJsonAsync("/api/v1/beneficiary/step-up/request", null, a.BenToken);
        var challengeId = (await JsonAsync(request)).GetProperty("challengeId").GetInt32();
        var code = Mail.LastCodeFor(a.Ben.Email);
        var wrong = code == "000000" ? "111111" : "000000";
        await AssertProblemAsync(await PostJsonAsync("/api/v1/beneficiary/step-up/verify", new { challengeId, code = wrong }, a.BenToken), 400, "INVALID_OTP");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/beneficiary/step-up/verify", new { challengeId = challengeId + 999, code }, a.BenToken), 400, "INVALID_OTP");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/beneficiary/step-up/verify", new { challengeId, code = "abc" }, a.BenToken), 400, "VALIDATION_FAILED");

        // Still locked out after the failed attempts.
        await AssertProblemAsync(await GetAsync("/api/v1/beneficiary/inheritances", a.BenToken), 403, "STEP_UP_REQUIRED");
    }

    [Fact]
    public async Task Given_GrantAndStepUp_When_ReadSecretAndDocument_Then_DecryptsAuditsAndOtherBeneficiaryGets404()
    {
        var a = await ArrangeAsync();
        var upload = await PostMultipartFileAsync($"/api/v1/vaults/{a.Vault.VaultId}/assets/{a.AssetId}/documents",
            CreateSamplePdfBytes("will"), "will.pdf", "application/pdf", a.OwnerToken, new Dictionary<string, string> { ["documentType"] = "Will" });
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        var documentId = (await JsonAsync(upload)).GetProperty("id").GetInt32();
        var grantId = await SeedGrantAsync(a.Vault, a.Ben.UserId);

        await StepUpAsync(a.Ben, a.BenToken);

        var list = await JsonAsync(await GetAsync("/api/v1/beneficiary/inheritances", a.BenToken));
        Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
        var item = list.GetProperty("items")[0];
        Assert.Equal(grantId, item.GetProperty("grantId").GetInt32());
        Assert.Equal(100m, item.GetProperty("percentage").GetDecimal());
        Assert.Equal("In_Progress", item.GetProperty("status").GetString());
        Assert.DoesNotContain("top-secret", list.GetRawText());

        var detailResponse = await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}", a.BenToken);
        Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
        Assert.Equal("no-store", detailResponse.Headers.CacheControl?.ToString());
        var detail = await JsonAsync(detailResponse);
        Assert.Equal("top-secret", detail.GetProperty("secret").GetProperty("seed").GetString());
        Assert.Equal("Follow asset handover steps.", detail.GetProperty("assetHandoverInstructions").GetString());
        Assert.Equal("Deliver sealed instructions to beneficiaries.", detail.GetProperty("vaultHandoverInstructions").GetString());

        var docs = await JsonAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents", a.BenToken));
        Assert.Equal(1, docs.GetArrayLength());
        Assert.Equal("will.pdf", docs[0].GetProperty("fileName").GetString());
        Assert.False(docs[0].TryGetProperty("storagePath", out _));

        var file = await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents/{documentId}/content", a.BenToken);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal(CreateSamplePdfBytes("will"), await file.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition?.DispositionType);

        await WithDbAsync(async db =>
        {
            Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == AuditActions.BeneficiaryAssetViewed && l.UserId == a.Ben.UserId
                && l.EntityType == "Asset" && l.EntityId == a.AssetId));
            Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == AuditActions.BeneficiaryDocumentDownloaded && l.UserId == a.Ben.UserId
                && l.EntityId == documentId));
            Assert.NotNull((await db.HandoverCases.SingleAsync(c => c.HandoverId == grantId)).FirstAccessedAt);
        });

        // The Owner sees the beneficiary's view in the vault access log (OWN-5).
        var log = await JsonAsync(await GetAsync($"/api/v1/owner/vaults/{a.Vault.VaultId}/access-log", a.OwnerToken));
        Assert.Contains("Beneficiary.AssetViewed", log.GetRawText());

        // Another beneficiary with a valid step-up but no grant: nothing is visible (404, empty list).
        await StepUpAsync(a.Other, a.OtherToken);
        Assert.Equal(0, (await JsonAsync(await GetAsync("/api/v1/beneficiary/inheritances", a.OtherToken))).GetProperty("totalCount").GetInt32());
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}", a.OtherToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents", a.OtherToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents/{documentId}/content", a.OtherToken), 404, "NOT_FOUND");
        // A document id that does not belong to the grant is 404 too.
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents/{documentId + 999}/content", a.BenToken), 404, "NOT_FOUND");
    }

    [Fact]
    public async Task Given_AllocationButNoGrant_When_StepUpDone_Then_NoAssetDataIsVisible()
    {
        var a = await ArrangeAsync();
        await StepUpAsync(a.Ben, a.BenToken);

        var list = await JsonAsync(await GetAsync("/api/v1/beneficiary/inheritances", a.BenToken));
        Assert.Equal(0, list.GetProperty("totalCount").GetInt32());
        await AssertProblemAsync(await GetAsync("/api/v1/beneficiary/inheritances/1", a.BenToken), 404, "NOT_FOUND");

        // A cancelled grant is not a grant either.
        var grantId = await SeedGrantAsync(a.Vault, a.Ben.UserId);
        await WithDbAsync(async db =>
        {
            (await db.HandoverCases.SingleAsync(c => c.HandoverId == grantId)).Status = HandoverCaseStatus.Cancelled;
            await db.SaveChangesAsync();
        });
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}", a.BenToken), 404, "NOT_FOUND");
    }

    [Fact]
    public async Task Given_VerifiedStepUp_When_ValidityPasses_Then_StepUpIsRequiredAgain()
    {
        var a = await ArrangeAsync();
        await SeedGrantAsync(a.Vault, a.Ben.UserId);
        await StepUpAsync(a.Ben, a.BenToken);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/beneficiary/inheritances", a.BenToken)).StatusCode);

        Time.Advance(TimeSpan.FromMinutes(16));
        var token = await LoginTokenAsync(a.Ben.Email);
        await AssertProblemAsync(await GetAsync("/api/v1/beneficiary/inheritances", token), 403, "STEP_UP_REQUIRED");
    }

    [Fact]
    public async Task Given_DocumentOfUngrantedAssetInSameVault_When_ReadAsGrantee_Then_404InListAndContent()
    {
        var a = await ArrangeAsync();
        var grantedUpload = await PostMultipartFileAsync($"/api/v1/vaults/{a.Vault.VaultId}/assets/{a.AssetId}/documents",
            CreateSamplePdfBytes("granted"), "granted.pdf", "application/pdf", a.OwnerToken, new Dictionary<string, string> { ["documentType"] = "Will" });
        Assert.Equal(HttpStatusCode.Created, grantedUpload.StatusCode);
        var grantedDocumentId = (await JsonAsync(grantedUpload)).GetProperty("id").GetInt32();

        var created = await PostJsonAsync($"/api/v1/vaults/{a.Vault.VaultId}/assets",
            new { name = "Second asset", category = "Other" }, a.OwnerToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var otherAssetId = (await JsonAsync(created)).GetProperty("id").GetInt32();
        var otherUpload = await PostMultipartFileAsync($"/api/v1/vaults/{a.Vault.VaultId}/assets/{otherAssetId}/documents",
            CreateSamplePdfBytes("not-granted"), "not-granted.pdf", "application/pdf", a.OwnerToken, new Dictionary<string, string> { ["documentType"] = "Will" });
        Assert.Equal(HttpStatusCode.Created, otherUpload.StatusCode);
        var otherDocumentId = (await JsonAsync(otherUpload)).GetProperty("id").GetInt32();

        // The vault is read-only once a case is open, so the grant is seeded after the uploads.
        var grantId = await SeedGrantAsync(a.Vault, a.Ben.UserId);
        await StepUpAsync(a.Ben, a.BenToken);

        var docs = await JsonAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents", a.BenToken));
        Assert.Equal(1, docs.GetArrayLength());
        Assert.Equal(grantedDocumentId, docs[0].GetProperty("id").GetInt32());
        Assert.DoesNotContain("not-granted", docs.GetRawText());

        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents/{grantedDocumentId}/content", a.BenToken)).StatusCode);
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents/{otherDocumentId}/content", a.BenToken), 404, "NOT_FOUND");
    }

    [Fact]
    public async Task Given_OneBeneficiaryVerified_When_AnotherWithoutStepUpReads_Then_403StepUpRequired()
    {
        var a = await ArrangeAsync();
        var grantId = await SeedGrantAsync(a.Vault, a.Ben.UserId);
        await StepUpAsync(a.Ben, a.BenToken);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}", a.BenToken)).StatusCode);

        await AssertProblemAsync(await GetAsync("/api/v1/beneficiary/inheritances", a.OtherToken), 403, "STEP_UP_REQUIRED");
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}", a.OtherToken), 403, "STEP_UP_REQUIRED");
        await AssertProblemAsync(await GetAsync($"/api/v1/beneficiary/inheritances/{grantId}/documents", a.OtherToken), 403, "STEP_UP_REQUIRED");
    }

    [Fact]
    public async Task Given_FiveWrongCodes_When_CorrectCodeSent_Then_StillInvalidOtp()
    {
        var a = await ArrangeAsync();
        await SeedGrantAsync(a.Vault, a.Ben.UserId);
        var request = await PostJsonAsync("/api/v1/beneficiary/step-up/request", null, a.BenToken);
        var challengeId = (await JsonAsync(request)).GetProperty("challengeId").GetInt32();
        var code = Mail.LastCodeFor(a.Ben.Email);
        var wrong = code == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(await PostJsonAsync("/api/v1/beneficiary/step-up/verify", new { challengeId, code = wrong }, a.BenToken), 400, "INVALID_OTP");
        }

        await AssertProblemAsync(await PostJsonAsync("/api/v1/beneficiary/step-up/verify", new { challengeId, code }, a.BenToken), 400, "INVALID_OTP");
        await AssertProblemAsync(await GetAsync("/api/v1/beneficiary/inheritances", a.BenToken), 403, "STEP_UP_REQUIRED");
    }
}
