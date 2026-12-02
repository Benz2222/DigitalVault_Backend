using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Exceptions;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>I2-I8: unique, filtered unique and one-to-one constraints. Violations must be DataConflictException.</summary>
public sealed class FoundationUniqueIndexTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _db;
    private readonly GraphBuilder _g;

    public FoundationUniqueIndexTests(PostgresFixture db)
    {
        _db = db;
        _g = new GraphBuilder(() => db.CreateContext());
    }

    private async Task ConflictAsync(object entity)
    {
        await using var ctx = _db.CreateContext();
        ctx.Add(entity);
        await Assert.ThrowsAsync<DataConflictException>(() => _db.CreateUnitOfWork(ctx).SaveChangesAsync());
    }

    private async Task OkAsync(object entity)
    {
        await using var ctx = _db.CreateContext();
        ctx.Add(entity);
        await _db.CreateUnitOfWork(ctx).SaveChangesAsync();
    }

    // ---- I2: one-to-one user children ----

    [Fact]
    public async Task I2_SecondAuthenticationForSameUser_Conflicts()
    {
        var u = await _g.UserAsync();
        await _g.SaveAsync(GraphBuilder.NewAuthentication(u.UserId));
        await ConflictAsync(GraphBuilder.NewAuthentication(u.UserId));
        await OkAsync(GraphBuilder.NewAuthentication((await _g.UserAsync()).UserId));
    }

    [Fact]
    public async Task I2_SecondProofOfLifeForSameUser_Conflicts()
    {
        var u = await _g.UserAsync();
        await _g.SaveAsync(GraphBuilder.NewProofOfLife(u.UserId));
        await ConflictAsync(GraphBuilder.NewProofOfLife(u.UserId));
    }

    [Fact]
    public async Task I2_TwoFactor_SameUserAndMethod_Conflicts_DifferentMethodAllowed()
    {
        var u = await _g.UserAsync();
        await _g.SaveAsync(GraphBuilder.NewTwoFactor(u.UserId, TwoFactorMethod.Email));
        await ConflictAsync(GraphBuilder.NewTwoFactor(u.UserId, TwoFactorMethod.Email));
        var pendingTotp = GraphBuilder.NewTwoFactor(u.UserId, TwoFactorMethod.Totp);
        pendingTotp.IsEnabled = false; // a different method is allowed while it is not enabled
        await OkAsync(pendingTotp);
    }

    [Fact]
    public async Task I2_TwoFactor_SecondEnabledMethodForSameUser_Conflicts()
    {
        var u = await _g.UserAsync();
        await _g.SaveAsync(GraphBuilder.NewTwoFactor(u.UserId, TwoFactorMethod.Email));
        await ConflictAsync(GraphBuilder.NewTwoFactor(u.UserId, TwoFactorMethod.Totp));
        await OkAsync(GraphBuilder.NewTwoFactor((await _g.UserAsync()).UserId, TwoFactorMethod.Totp)); // another user is unaffected
    }

    // ---- I3: refresh tokens ----

    [Fact]
    public async Task I3_DuplicateTokenHash_Conflicts()
    {
        var u = await _g.UserAsync();
        var first = await _g.SaveAsync(GraphBuilder.NewRefreshToken(u.UserId));
        var dup = GraphBuilder.NewRefreshToken(u.UserId);
        dup.TokenHash = first.TokenHash;
        await ConflictAsync(dup);
    }

    [Fact]
    public async Task I3_ReplacedByTokenId_UniqueWhenNotNull_ManyNullsAllowed()
    {
        var u = await _g.UserAsync();
        var family = Guid.NewGuid();
        var next = await _g.SaveAsync(GraphBuilder.NewRefreshToken(u.UserId, family));
        var a = GraphBuilder.NewRefreshToken(u.UserId, family);
        a.ReplacedByTokenId = next.Id;
        a.RevokedAt = GraphBuilder.T0;
        a.RevokedReason = RefreshTokenRevokedReason.Rotated;
        await OkAsync(a);

        var b = GraphBuilder.NewRefreshToken(u.UserId, family);
        b.ReplacedByTokenId = next.Id;
        b.RevokedAt = GraphBuilder.T0;
        b.RevokedReason = RefreshTokenRevokedReason.Rotated;
        await ConflictAsync(b);

        // NULLs do not collide.
        await OkAsync(GraphBuilder.NewRefreshToken(u.UserId, family));
        await OkAsync(GraphBuilder.NewRefreshToken(u.UserId, family));
    }

    // ---- I4: encryption keys ----

    [Fact]
    public async Task I4_EncryptionKey_SameAssetAndVersion_Conflicts_NewVersionAllowed()
    {
        var (_, _, asset) = await _g.AssetGraphAsync();
        await _g.SaveAsync(GraphBuilder.NewEncryptionKey(asset.AssetId, 1));
        await ConflictAsync(GraphBuilder.NewEncryptionKey(asset.AssetId, 1));
        await OkAsync(GraphBuilder.NewEncryptionKey(asset.AssetId, 2));

        var (_, _, other) = await _g.AssetGraphAsync();
        await OkAsync(GraphBuilder.NewEncryptionKey(other.AssetId, 1));
    }

    // ---- I5: death certificate ----

    [Fact]
    public async Task I5_SecondActiveDeathCertificateForRequest_Conflicts()
    {
        var (_, executor, _, request) = await _g.RequestGraphAsync();
        await _g.SaveAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId));
        await ConflictAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId));
    }

    [Fact]
    public async Task I5_SupersededOrOtherTypes_DoNotCountAgainstTheActiveDeathCertificate()
    {
        var (_, executor, _, request) = await _g.RequestGraphAsync();
        await _g.SaveAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId));
        await OkAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId, HandoverDocumentType.DeathCertificate, HandoverDocumentStatus.Superseded));
        await OkAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId, HandoverDocumentType.DeathCertificate, HandoverDocumentStatus.Superseded));
        await OkAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId, HandoverDocumentType.SupportingEvidence));
        await OkAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId, HandoverDocumentType.SupportingEvidence));
    }

    [Fact]
    public async Task I5_SupersedeThenSaveThenAddNew_InSeparateSaves_Works_AndOtherRequestUnaffected()
    {
        var (_, executor, vault, request) = await _g.RequestGraphAsync();
        var first = await _g.SaveAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId));

        await using (var ctx = _db.CreateContext())
        {
            var uow = _db.CreateUnitOfWork(ctx);
            await uow.ExecuteInTransactionAsync(async ct =>
            {
                var doc = await ctx.HandoverDocuments.SingleAsync(d => d.HandoverDocumentId == first.HandoverDocumentId, ct);
                doc.Status = HandoverDocumentStatus.Superseded;
                await uow.SaveChangesAsync(ct);
                ctx.HandoverDocuments.Add(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId));
            });
        }

        // another request in another vault may have its own active certificate
        var otherVault = await _g.VaultAsync();
        var otherRequest = await _g.SaveAsync(GraphBuilder.NewHandoverRequest(otherVault.VaultId, executor.UserId));
        await OkAsync(GraphBuilder.NewHandoverDocument(otherRequest.RequestId, executor.UserId));
        Assert.NotEqual(vault.VaultId, otherVault.VaultId);
    }

    // ---- I6: beneficiary allocation ----

    [Fact]
    public async Task I6_DuplicateActiveAllocation_Conflicts()
    {
        var (_, _, asset) = await _g.AssetGraphAsync();
        var ben = await _g.UserAsync();
        await _g.SaveAsync(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, 40));
        await ConflictAsync(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, 10));
    }

    [Fact]
    public async Task I6_RevokedDuplicatesAllowed_OtherBeneficiaryOrAssetAllowed()
    {
        var (_, vault, asset) = await _g.AssetGraphAsync();
        var ben = await _g.UserAsync();
        await _g.SaveAsync(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, 40));
        await OkAsync(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, 40, BeneficiaryAssignmentStatus.Revoked));
        await OkAsync(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, 40, BeneficiaryAssignmentStatus.Revoked));
        await OkAsync(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, (await _g.UserAsync()).UserId, 40));
        var asset2 = await _g.SaveAsync(GraphBuilder.NewAsset(vault.VaultId));
        await OkAsync(GraphBuilder.NewBeneficiaryAssignment(asset2.AssetId, ben.UserId, 40));
    }

    [Fact]
    public async Task I6_ReplaceOpenAllocation_EndOldThenSaveThenAddNew_InOneTransaction_Works()
    {
        var (_, _, asset) = await _g.AssetGraphAsync();
        var ben = await _g.UserAsync();
        var old = await _g.SaveAsync(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, 40));

        await using var ctx = _db.CreateContext();
        var uow = _db.CreateUnitOfWork(ctx);
        await uow.ExecuteInTransactionAsync(async ct =>
        {
            var row = await ctx.BeneficiaryAssignments.SingleAsync(a => a.AssignmentId == old.AssignmentId, ct);
            row.Status = BeneficiaryAssignmentStatus.Revoked;
            await uow.SaveChangesAsync(ct);
            ctx.BeneficiaryAssignments.Add(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, 60));
        });

        await using var read = _db.CreateContext();
        var rows = await read.BeneficiaryAssignments.AsNoTracking().Where(a => a.AssetId == asset.AssetId).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Single(rows, r => r.Status == BeneficiaryAssignmentStatus.Active && r.Allocation == 60m);
    }

    // ---- I7: executor assignment (single open slot per vault) ----

    [Theory]
    [InlineData(ExecutorAssignmentStatus.Pending, ExecutorAssignmentStatus.Pending)]
    [InlineData(ExecutorAssignmentStatus.Pending, ExecutorAssignmentStatus.Active)]
    [InlineData(ExecutorAssignmentStatus.Active, ExecutorAssignmentStatus.Pending)]
    [InlineData(ExecutorAssignmentStatus.Active, ExecutorAssignmentStatus.Active)]
    public async Task I7_SecondOpenExecutorAssignmentForVault_Conflicts(ExecutorAssignmentStatus existing, ExecutorAssignmentStatus incoming)
    {
        var owner = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var e1 = await _g.UserAsync();
        var e2 = await _g.UserAsync();
        await _g.SaveAsync(GraphBuilder.NewExecutorAssignment(vault.VaultId, e1.UserId, existing));
        await ConflictAsync(GraphBuilder.NewExecutorAssignment(vault.VaultId, e2.UserId, incoming));
    }

    [Theory]
    [InlineData(ExecutorAssignmentStatus.Declined)]
    [InlineData(ExecutorAssignmentStatus.Revoked)]
    [InlineData(ExecutorAssignmentStatus.Replaced)]
    [InlineData(ExecutorAssignmentStatus.Completed)]
    public async Task I7_ClosedExecutorAssignments_DoNotBlockNewOpenOne_AndCanRepeat(ExecutorAssignmentStatus closed)
    {
        var owner = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var e1 = await _g.UserAsync();
        await _g.SaveAsync(GraphBuilder.NewExecutorAssignment(vault.VaultId, e1.UserId, closed));
        await OkAsync(GraphBuilder.NewExecutorAssignment(vault.VaultId, e1.UserId, closed));
        await OkAsync(GraphBuilder.NewExecutorAssignment(vault.VaultId, e1.UserId, ExecutorAssignmentStatus.Pending));
    }

    [Fact]
    public async Task I7_OpenAssignmentsOnDifferentVaults_AreIndependent()
    {
        var e = await _g.UserAsync();
        var v1 = await _g.VaultAsync();
        var v2 = await _g.VaultAsync();
        await _g.SaveAsync(GraphBuilder.NewExecutorAssignment(v1.VaultId, e.UserId));
        await OkAsync(GraphBuilder.NewExecutorAssignment(v2.VaultId, e.UserId));
    }

    [Fact]
    public async Task I7_ReplaceExecutor_EndOldSaveThenAddNew_InOneTransaction_Works()
    {
        var vault = await _g.VaultAsync();
        var e1 = await _g.UserAsync();
        var e2 = await _g.UserAsync();
        var old = await _g.SaveAsync(GraphBuilder.NewExecutorAssignment(vault.VaultId, e1.UserId, ExecutorAssignmentStatus.Active));

        await using var ctx = _db.CreateContext();
        var uow = _db.CreateUnitOfWork(ctx);
        await uow.ExecuteInTransactionAsync(async ct =>
        {
            var row = await ctx.ExecutorAssignments.SingleAsync(x => x.ExecutorAssignmentId == old.ExecutorAssignmentId, ct);
            row.Status = ExecutorAssignmentStatus.Replaced;
            row.EndedAt = GraphBuilder.T0;
            row.EndReason = "reassigned";
            await uow.SaveChangesAsync(ct);
            ctx.ExecutorAssignments.Add(GraphBuilder.NewExecutorAssignment(vault.VaultId, e2.UserId, ExecutorAssignmentStatus.Pending));
        });

        await using var read = _db.CreateContext();
        var rows = await read.ExecutorAssignments.AsNoTracking().Where(x => x.VaultId == vault.VaultId).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Single(rows, r => r.Status == ExecutorAssignmentStatus.Pending && r.ExecutorId == e2.UserId);
    }

    // ---- I8: handover requests / cases / receipts ----

    [Theory]
    [MemberData(nameof(OpenPairs))]
    public async Task I8_SecondOpenHandoverRequestForVault_Conflicts(HandoverRequestStatus first, HandoverRequestStatus second)
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        await _g.SaveAsync(GraphBuilder.NewHandoverRequest(vault.VaultId, executor.UserId, first));
        await ConflictAsync(GraphBuilder.NewHandoverRequest(vault.VaultId, executor.UserId, second));
    }

    public static TheoryData<HandoverRequestStatus, HandoverRequestStatus> OpenPairs()
    {
        var data = new TheoryData<HandoverRequestStatus, HandoverRequestStatus>();
        foreach (var a in StatusSets.OpenHandoverRequest)
        {
            data.Add(a, StatusSets.OpenHandoverRequest[(StatusSets.OpenHandoverRequest.ToList().IndexOf(a) + 1) % StatusSets.OpenHandoverRequest.Count]);
            data.Add(a, a);
        }

        return data;
    }

    [Theory]
    [InlineData(HandoverRequestStatus.Completed)]
    [InlineData(HandoverRequestStatus.Rejected)]
    [InlineData(HandoverRequestStatus.Declined)]
    [InlineData(HandoverRequestStatus.Cancelled)]
    public async Task I8_TerminalRequestsDoNotBlockNewOpenRequest_AndMayRepeat(HandoverRequestStatus terminal)
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        await _g.SaveAsync(GraphBuilder.NewHandoverRequest(vault.VaultId, executor.UserId, terminal));
        await OkAsync(GraphBuilder.NewHandoverRequest(vault.VaultId, executor.UserId, terminal));
        await OkAsync(GraphBuilder.NewHandoverRequest(vault.VaultId, executor.UserId, HandoverRequestStatus.Pending_Executor));
    }

    [Fact]
    public async Task I8_HandoverCase_SameRequestAndAllocation_Conflicts()
    {
        var g = await _g.CaseGraphAsync();
        await _g.SaveAsync(GraphBuilder.NewHandoverCase(g.Request.RequestId, g.Allocation.AssignmentId));
        await ConflictAsync(GraphBuilder.NewHandoverCase(g.Request.RequestId, g.Allocation.AssignmentId));

        var other = await _g.SaveAsync(GraphBuilder.NewBeneficiaryAssignment(g.Asset.AssetId, (await _g.UserAsync()).UserId, 10));
        await OkAsync(GraphBuilder.NewHandoverCase(g.Request.RequestId, other.AssignmentId));
    }

    [Fact]
    public async Task I8_BeneficiaryReceipt_OnePerCase()
    {
        var g = await _g.CaseGraphAsync();
        var @case = await _g.SaveAsync(GraphBuilder.NewHandoverCase(g.Request.RequestId, g.Allocation.AssignmentId));
        await _g.SaveAsync(GraphBuilder.NewReceipt(@case.HandoverId, g.Beneficiary.UserId));
        await ConflictAsync(GraphBuilder.NewReceipt(@case.HandoverId, g.Beneficiary.UserId));
    }

    // ---- transaction-level behaviour ----

    [Fact]
    public async Task I8_ConflictInsideTransaction_RollsBackWholeOperation_AndSurfacesAsConflict()
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        await _g.SaveAsync(GraphBuilder.NewHandoverRequest(vault.VaultId, executor.UserId, HandoverRequestStatus.Draft));
        var marker = GraphBuilder.NewUser();

        await using var ctx = _db.CreateContext();
        var uow = _db.CreateUnitOfWork(ctx);
        await Assert.ThrowsAsync<DataConflictException>(() => uow.ExecuteInTransactionAsync(ct =>
        {
            ctx.Users.Add(marker);
            ctx.HandoverRequests.Add(GraphBuilder.NewHandoverRequest(vault.VaultId, executor.UserId, HandoverRequestStatus.Pending_Legal));
            return Task.CompletedTask;
        }));

        await using var read = _db.CreateContext();
        Assert.False(await read.Users.AnyAsync(u => u.Email == marker.Email));
    }
}
