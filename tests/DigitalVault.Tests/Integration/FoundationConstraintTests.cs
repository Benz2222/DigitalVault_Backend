using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Exceptions;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>I1: CHECK constraints (violations surface as a non-conflict DataAccessException) and valid boundary values.</summary>
public sealed class FoundationConstraintTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _db;
    private readonly GraphBuilder _g;

    public FoundationConstraintTests(PostgresFixture db)
    {
        _db = db;
        _g = new GraphBuilder(() => db.CreateContext());
    }

    private async Task<DataAccessException> InsertExpectingCheckViolationAsync(object entity, string constraintName)
    {
        await using var ctx = _db.CreateContext();
        ctx.Add(entity);
        var ex = await Assert.ThrowsAnyAsync<DataAccessException>(() => _db.CreateUnitOfWork(ctx).SaveChangesAsync());
        Assert.IsNotType<DataConflictException>(ex);
        Assert.IsNotType<DataConcurrencyException>(ex);
        Assert.Contains(constraintName, FullMessage(ex));
        return ex;
    }

    private async Task InsertOkAsync(object entity)
    {
        await using var ctx = _db.CreateContext();
        ctx.Add(entity);
        await _db.CreateUnitOfWork(ctx).SaveChangesAsync();
    }

    private static string FullMessage(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException!)
        {
            parts.Add(e.Message);
            if (e.InnerException is null) break;
        }

        return string.Join(" | ", parts);
    }

    // ---- invalid enum values (cast of an undefined number is persisted as the string "99") ----

    public static TheoryData<string> EnumChecks => new()
    {
        "USERS.Status", "DIGITAL_VAULTS.Status", "DIGITAL_ASSETS.Status", "ASSET_DOCUMENTS.Status", "ASSET_DOCUMENTS.DocumentType",
        "BENEFICIARY_ASSIGNMENTS.Status", "EXECUTOR_ASSIGNMENTS.Status", "EXECUTOR_ASSIGNMENTS.AssignmentMethod",
        "HANDOVER_REQUESTS.Status", "HANDOVER_REQUESTS.RequestType", "HANDOVER_CASES.Status", "HANDOVER_DOCUMENTS.DocumentType",
        "HANDOVER_DOCUMENTS.Status", "LEGAL_VERIFICATIONS.Status", "PROOF_OF_LIFE.Status", "TWO_FACTOR_AUTHS.Method",
        "REFRESH_TOKENS.RevokedReason",
    };

    [Theory]
    [MemberData(nameof(EnumChecks))]
    public async Task I1_InvalidEnumValue_IsRejectedByCheckConstraint(string tableColumn)
    {
        var user = await _g.UserAsync();
        var other = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(user.UserId));
        var asset = await _g.SaveAsync(GraphBuilder.NewAsset(vault.VaultId));
        var request = await _g.SaveAsync(GraphBuilder.NewHandoverRequest(vault.VaultId, other.UserId));
        var allocation = await _g.SaveAsync(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, other.UserId));

        object entity;
        switch (tableColumn)
        {
            case "USERS.Status": { var e = GraphBuilder.NewUser(); e.Status = (UserStatus)99; entity = e; break; }
            case "DIGITAL_VAULTS.Status": { var e = GraphBuilder.NewVault(user.UserId); e.Status = (VaultStatus)99; entity = e; break; }
            case "DIGITAL_ASSETS.Status": { var e = GraphBuilder.NewAsset(vault.VaultId); e.Status = (AssetStatus)99; entity = e; break; }
            case "ASSET_DOCUMENTS.Status": { var e = GraphBuilder.NewAssetDocument(asset.AssetId, user.UserId); e.Status = (AssetDocumentStatus)99; entity = e; break; }
            case "ASSET_DOCUMENTS.DocumentType": { var e = GraphBuilder.NewAssetDocument(asset.AssetId, user.UserId); e.DocumentType = (AssetDocumentType)99; entity = e; break; }
            case "BENEFICIARY_ASSIGNMENTS.Status": { var e = GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, user.UserId); e.Status = (BeneficiaryAssignmentStatus)99; entity = e; break; }
            case "EXECUTOR_ASSIGNMENTS.Status": { var e = GraphBuilder.NewExecutorAssignment(vault.VaultId, other.UserId); e.Status = (ExecutorAssignmentStatus)99; entity = e; break; }
            case "EXECUTOR_ASSIGNMENTS.AssignmentMethod": { var e = GraphBuilder.NewExecutorAssignment(vault.VaultId, other.UserId); e.AssignmentMethod = (ExecutorAssignmentMethod)99; entity = e; break; }
            case "HANDOVER_REQUESTS.Status": { var e = GraphBuilder.NewHandoverRequest(vault.VaultId, other.UserId, (HandoverRequestStatus)99); entity = e; break; }
            case "HANDOVER_REQUESTS.RequestType": { var e = GraphBuilder.NewHandoverRequest(vault.VaultId, other.UserId, HandoverRequestStatus.Completed); e.RequestType = (HandoverRequestType)99; entity = e; break; }
            case "HANDOVER_CASES.Status": { var e = GraphBuilder.NewHandoverCase(request.RequestId, allocation.AssignmentId); e.Status = (HandoverCaseStatus)99; entity = e; break; }
            case "HANDOVER_DOCUMENTS.DocumentType": { var e = GraphBuilder.NewHandoverDocument(request.RequestId, other.UserId); e.DocumentType = (HandoverDocumentType)99; entity = e; break; }
            case "HANDOVER_DOCUMENTS.Status": { var e = GraphBuilder.NewHandoverDocument(request.RequestId, other.UserId); e.Status = (HandoverDocumentStatus)99; entity = e; break; }
            case "LEGAL_VERIFICATIONS.Status": { var e = GraphBuilder.NewLegalVerification(request.RequestId, other.UserId); e.Status = (LegalVerificationStatus)99; entity = e; break; }
            case "PROOF_OF_LIFE.Status": { var e = GraphBuilder.NewProofOfLife(user.UserId); e.Status = (ProofOfLifeStatus)99; entity = e; break; }
            case "TWO_FACTOR_AUTHS.Method": { var e = GraphBuilder.NewTwoFactor(user.UserId); e.Method = (TwoFactorMethod)99; entity = e; break; }
            case "REFRESH_TOKENS.RevokedReason": { var e = GraphBuilder.NewRefreshToken(user.UserId); e.RevokedAt = GraphBuilder.T0; e.RevokedReason = (RefreshTokenRevokedReason)99; entity = e; break; }
            default: throw new InvalidOperationException(tableColumn);
        }

        var parts = tableColumn.Split('.');
        await InsertExpectingCheckViolationAsync(entity, $"CK_{parts[0]}_{parts[1]}");
    }

    [Fact]
    public async Task I1_RawStatusString_NotInEnum_IsRejected_AndEveryValidValueIsAccepted()
    {
        var user = await _g.UserAsync();
        await using (var ctx = _db.CreateContext())
        {
            var ex = await Assert.ThrowsAnyAsync<Npgsql.PostgresException>(() => ctx.Database.ExecuteSqlRawAsync(
                "UPDATE \"USERS\" SET \"Status\" = 'Bogus' WHERE \"UserId\" = {0}", user.UserId));
            Assert.Contains("CK_USERS_Status", FullMessage(ex));
        }

        foreach (var status in Enum.GetValues<UserStatus>())
        {
            await _g.SaveAsync(GraphBuilder.NewUser(status));
        }

        foreach (var status in Enum.GetValues<HandoverRequestStatus>().Where(s => !StatusSets.OpenHandoverRequest.Contains(s)))
        {
            var vault = await _g.VaultAsync();
            await _g.SaveAsync(GraphBuilder.NewHandoverRequest(vault.VaultId, user.UserId, status));
        }
    }

    // ---- Allocation ----

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("100.01")]
    [InlineData("-0.01")]
    public async Task I1_Allocation_OutOfRange_IsRejected(string value)
    {
        var (_, _, asset) = await _g.AssetGraphAsync();
        var ben = await _g.UserAsync();
        var entity = GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
        await InsertExpectingCheckViolationAsync(entity, "CK_BENEFICIARY_ASSIGNMENTS_Allocation");
    }

    [Theory]
    [InlineData("0.01")]
    [InlineData("50")]
    [InlineData("100")]
    public async Task I1_Allocation_InRange_IsAccepted(string value)
    {
        var (_, _, asset) = await _g.AssetGraphAsync();
        var ben = await _g.UserAsync();
        await InsertOkAsync(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));
    }

    // ---- SizeBytes / ReviewRound ----

    [Theory]
    [InlineData(0L)]
    [InlineData(-5L)]
    public async Task I1_AssetDocument_SizeBytesNotPositive_IsRejected(long size)
    {
        var (owner, _, asset) = await _g.AssetGraphAsync();
        var doc = GraphBuilder.NewAssetDocument(asset.AssetId, owner.UserId);
        doc.SizeBytes = size;
        await InsertExpectingCheckViolationAsync(doc, "CK_ASSET_DOCUMENTS_SizeBytes");
    }

    [Fact]
    public async Task I1_AssetDocument_SizeBytesOne_IsAccepted()
    {
        var (owner, _, asset) = await _g.AssetGraphAsync();
        var doc = GraphBuilder.NewAssetDocument(asset.AssetId, owner.UserId);
        doc.SizeBytes = 1;
        await InsertOkAsync(doc);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public async Task I1_HandoverDocument_SizeBytesNotPositive_IsRejected(long size)
    {
        var (_, executor, _, request) = await _g.RequestGraphAsync();
        var doc = GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId);
        doc.SizeBytes = size;
        await InsertExpectingCheckViolationAsync(doc, "CK_HANDOVER_DOCUMENTS_SizeBytes");
    }

    [Fact]
    public async Task I1_HandoverDocument_NegativeReviewRound_IsRejected_ZeroAndPositiveAccepted()
    {
        var (_, executor, _, request) = await _g.RequestGraphAsync();
        var bad = GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId, HandoverDocumentType.SupportingEvidence);
        bad.ReviewRound = -1;
        await InsertExpectingCheckViolationAsync(bad, "CK_HANDOVER_DOCUMENTS_ReviewRound");

        await InsertOkAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId, HandoverDocumentType.SupportingEvidence));
        var second = GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId, HandoverDocumentType.SupportingEvidence);
        second.ReviewRound = 3;
        await InsertOkAsync(second);
    }

    // ---- TOTP secret ----

    [Fact]
    public async Task I1_TotpWithoutSecret_IsRejected()
    {
        var user = await _g.UserAsync();
        var tf = GraphBuilder.NewTwoFactor(user.UserId, TwoFactorMethod.Totp);
        tf.SecretEncrypted = null;
        await InsertExpectingCheckViolationAsync(tf, "CK_TWO_FACTOR_AUTHS_SecretEncrypted");
    }

    [Fact]
    public async Task I1_TotpWithSecret_AndEmailWithoutSecret_AreAccepted()
    {
        var user = await _g.UserAsync();
        await InsertOkAsync(GraphBuilder.NewTwoFactor(user.UserId, TwoFactorMethod.Totp));
        var pendingEmail = GraphBuilder.NewTwoFactor(user.UserId, TwoFactorMethod.Email);
        pendingEmail.IsEnabled = false; // only one method can be enabled at a time
        await InsertOkAsync(pendingEmail);
    }

    // ---- Executor candidate pool ----

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task I1_SystemRandom_WithoutPositivePool_IsRejected(int? pool)
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var ea = GraphBuilder.NewExecutorAssignment(vault.VaultId, executor.UserId, method: ExecutorAssignmentMethod.SystemRandom);
        ea.CandidatePoolSize = pool;
        await InsertExpectingCheckViolationAsync(ea, "CK_EXECUTOR_ASSIGNMENTS_CandidatePoolSize");
    }

    [Theory]
    [InlineData(ExecutorAssignmentMethod.OwnerNominated)]
    [InlineData(ExecutorAssignmentMethod.AdminReassigned)]
    public async Task I1_NonRandomMethod_WithPoolSize_IsRejected_AndWithoutIsAccepted(ExecutorAssignmentMethod method)
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var bad = GraphBuilder.NewExecutorAssignment(vault.VaultId, executor.UserId, method: method);
        bad.CandidatePoolSize = 2;
        await InsertExpectingCheckViolationAsync(bad, "CK_EXECUTOR_ASSIGNMENTS_CandidatePoolSize");

        var ok = GraphBuilder.NewExecutorAssignment(vault.VaultId, executor.UserId, method: method);
        ok.CandidatePoolSize = null;
        await InsertOkAsync(ok);
    }

    [Fact]
    public async Task I1_SystemRandom_WithPoolOfOne_IsAccepted_AndSystemAssignerIsNull()
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var ea = GraphBuilder.NewExecutorAssignment(vault.VaultId, executor.UserId, method: ExecutorAssignmentMethod.SystemRandom);
        ea.CandidatePoolSize = 1;
        ea.AssignedByUserId = null;
        await InsertOkAsync(ea);
    }

    [Fact]
    public async Task I1_ExecutorAssignment_AssignedByUnknownUser_ViolatesForeignKey()
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var ea = GraphBuilder.NewExecutorAssignment(vault.VaultId, executor.UserId);
        ea.AssignedByUserId = int.MaxValue;
        await using var ctx = _db.CreateContext();
        ctx.Add(ea);
        var ex = await Assert.ThrowsAnyAsync<DataAccessException>(() => _db.CreateUnitOfWork(ctx).SaveChangesAsync());
        Assert.IsNotType<DataConflictException>(ex);
    }

    // ---- Refresh token revoked pair ----

    [Fact]
    public async Task I1_RefreshToken_RevokedAtWithoutReason_IsRejected()
    {
        var user = await _g.UserAsync();
        var t = GraphBuilder.NewRefreshToken(user.UserId);
        t.RevokedAt = GraphBuilder.T0;
        await InsertExpectingCheckViolationAsync(t, "CK_REFRESH_TOKENS_Revoked");
    }

    [Fact]
    public async Task I1_RefreshToken_ReasonWithoutRevokedAt_IsRejected()
    {
        var user = await _g.UserAsync();
        var t = GraphBuilder.NewRefreshToken(user.UserId);
        t.RevokedReason = RefreshTokenRevokedReason.Logout;
        await InsertExpectingCheckViolationAsync(t, "CK_REFRESH_TOKENS_Revoked");
    }

    [Fact]
    public async Task I1_RefreshToken_BothOrNeitherRevokedFields_AreAccepted()
    {
        var user = await _g.UserAsync();
        await InsertOkAsync(GraphBuilder.NewRefreshToken(user.UserId));
        var revoked = GraphBuilder.NewRefreshToken(user.UserId);
        revoked.RevokedAt = GraphBuilder.T0;
        revoked.RevokedReason = RefreshTokenRevokedReason.Rotated;
        await InsertOkAsync(revoked);
    }

    // ---- Column shape ----

    [Fact]
    public async Task I1_RefreshTokenHash_Of65Characters_IsRejectedOrTruncationFails()
    {
        var user = await _g.UserAsync();
        var t = GraphBuilder.NewRefreshToken(user.UserId);
        t.TokenHash = new string('a', 65);
        await using var ctx = _db.CreateContext();
        ctx.Add(t);
        await Assert.ThrowsAnyAsync<DataAccessException>(() => _db.CreateUnitOfWork(ctx).SaveChangesAsync());
    }

    [Fact]
    public async Task I1_RoundTrip_PersistsEncryptedBlobsAndNewColumns()
    {
        var (_, _, asset) = await _g.AssetGraphAsync();
        await using (var ctx = _db.CreateContext())
        {
            var a = await ctx.DigitalAssets.SingleAsync(x => x.AssetId == asset.AssetId);
            a.EncryptedPayload = [1, 2, 3, 4];
            a.HandoverInstructionsEncrypted = [9, 9];
            await ctx.SaveChangesAsync();
        }

        await using var read = _db.CreateContext();
        var back = await read.DigitalAssets.AsNoTracking().SingleAsync(x => x.AssetId == asset.AssetId);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, back.EncryptedPayload);
        Assert.Equal(new byte[] { 9, 9 }, back.HandoverInstructionsEncrypted);
        Assert.Equal(AssetStatus.Active, back.Status);
    }
}
