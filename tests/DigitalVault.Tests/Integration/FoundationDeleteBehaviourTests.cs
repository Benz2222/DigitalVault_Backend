using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Exceptions;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>I9: Restrict protects evidence/history; only the technical USERS cascades remove rows. Plus role seed.</summary>
public sealed class FoundationDeleteBehaviourTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _db;
    private readonly GraphBuilder _g;

    public FoundationDeleteBehaviourTests(PostgresFixture db)
    {
        _db = db;
        _g = new GraphBuilder(() => db.CreateContext());
    }

    private async Task AssertDeleteBlockedAsync<T>(Func<TestDbContext, Task<T>> load)
        where T : class
    {
        await using var ctx = _db.CreateContext();
        var entity = await load(ctx);
        var key = ctx.Entry(entity).Property(ctx.Entry(entity).Metadata.FindPrimaryKey()!.Properties[0].Name).CurrentValue!;
        ctx.Remove(entity);
        var ex = await Assert.ThrowsAnyAsync<DataAccessException>(() => _db.CreateUnitOfWork(ctx).SaveChangesAsync());
        Assert.IsNotType<DataConflictException>(ex);
        Assert.IsNotType<DataConcurrencyException>(ex);

        await using var verify = _db.CreateContext();
        Assert.NotNull(await verify.FindAsync(typeof(T), key));
    }

    [Fact]
    public async Task I9_RoleSeed_HasFiveRowsWithFixedIds()
    {
        await using var ctx = _db.CreateContext();
        var roles = await ctx.Roles.AsNoTracking().OrderBy(r => r.RoleId).ToListAsync();
        Assert.Equal(
            [(1, "Admin"), (2, "Owner"), (3, "Executor"), (4, "Beneficiary"), (5, "LegalVerifier")],
            roles.Select(r => (r.RoleId, r.RoleName)).ToArray());
    }

    [Fact]
    public async Task I9_DeletingUserWhoOwnsAVault_IsBlocked()
    {
        var vault = await _g.VaultAsync();
        await AssertDeleteBlockedAsync(c => c.Users.SingleAsync(u => u.UserId == vault.OwnerId));
    }

    [Fact]
    public async Task I9_DeletingVaultWithAssets_IsBlocked()
    {
        var (_, vault, _) = await _g.AssetGraphAsync();
        await AssertDeleteBlockedAsync(c => c.DigitalVaults.SingleAsync(v => v.VaultId == vault.VaultId));
    }

    [Fact]
    public async Task I9_DeletingAssetWithDocuments_IsBlocked()
    {
        var (owner, _, asset) = await _g.AssetGraphAsync();
        await _g.SaveAsync(GraphBuilder.NewAssetDocument(asset.AssetId, owner.UserId));
        await AssertDeleteBlockedAsync(c => c.DigitalAssets.SingleAsync(a => a.AssetId == asset.AssetId));
    }

    [Fact]
    public async Task I9_DeletingAssetWithEncryptionKey_IsBlocked()
    {
        var (_, _, asset) = await _g.AssetGraphAsync();
        await _g.SaveAsync(GraphBuilder.NewEncryptionKey(asset.AssetId));
        await AssertDeleteBlockedAsync(c => c.DigitalAssets.SingleAsync(a => a.AssetId == asset.AssetId));
    }

    [Fact]
    public async Task I9_DeletingHandoverRequestWithDeathCertificate_IsBlocked()
    {
        var (_, executor, _, request) = await _g.RequestGraphAsync();
        await _g.SaveAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId));
        await AssertDeleteBlockedAsync(c => c.HandoverRequests.SingleAsync(r => r.RequestId == request.RequestId));
    }

    [Fact]
    public async Task I9_DeletingUserWhoUploadedEvidence_IsBlocked()
    {
        var (_, executor, _, request) = await _g.RequestGraphAsync();
        await _g.SaveAsync(GraphBuilder.NewHandoverDocument(request.RequestId, executor.UserId));
        await AssertDeleteBlockedAsync(c => c.Users.SingleAsync(u => u.UserId == executor.UserId));
    }

    [Fact]
    public async Task I9_DeletingBeneficiaryAllocationReferencedByCase_IsBlocked()
    {
        var g = await _g.CaseGraphAsync();
        await _g.SaveAsync(GraphBuilder.NewHandoverCase(g.Request.RequestId, g.Allocation.AssignmentId));
        await AssertDeleteBlockedAsync(c => c.BeneficiaryAssignments.SingleAsync(a => a.AssignmentId == g.Allocation.AssignmentId));
    }

    [Fact]
    public async Task I9_DeletingUserWithAuditLog_IsBlocked_NotSetNull()
    {
        var user = await _g.UserAsync();
        var log = await _g.SaveAsync(GraphBuilder.NewAuditLog(user.UserId));
        await AssertDeleteBlockedAsync(c => c.Users.SingleAsync(u => u.UserId == user.UserId));

        await using var read = _db.CreateContext();
        Assert.Equal(user.UserId, (await read.AuditLogs.AsNoTracking().SingleAsync(l => l.LogId == log.LogId)).UserId);
    }

    [Fact]
    public async Task I9_DeletingRoleAssignedToUser_IsBlocked()
    {
        var user = await _g.UserAsync();
        await using (var ctx = _db.CreateContext())
        {
            var u = await ctx.Users.SingleAsync(x => x.UserId == user.UserId);
            u.Roles.Add(await ctx.Roles.SingleAsync(r => r.RoleName == "Owner"));
            await ctx.SaveChangesAsync();
        }

        await AssertDeleteBlockedAsync(c => c.Roles.SingleAsync(r => r.RoleName == "Owner"));
    }

    [Fact]
    public async Task I9_DeletingUserWithOnlyAuthTwoFactorTokensAndRoles_CascadesAndKeepsRole()
    {
        var user = await _g.UserAsync();
        await _g.SaveAsync(GraphBuilder.NewAuthentication(user.UserId));
        await _g.SaveAsync(GraphBuilder.NewTwoFactor(user.UserId, TwoFactorMethod.Totp));
        var family = Guid.NewGuid();
        var newer = await _g.SaveAsync(GraphBuilder.NewRefreshToken(user.UserId, family));
        var older = GraphBuilder.NewRefreshToken(user.UserId, family);
        older.ReplacedByTokenId = newer.Id;
        older.RevokedAt = GraphBuilder.T0;
        older.RevokedReason = RefreshTokenRevokedReason.Rotated;
        await _g.SaveAsync(older);
        await using (var ctx = _db.CreateContext())
        {
            var u = await ctx.Users.SingleAsync(x => x.UserId == user.UserId);
            u.Roles.Add(await ctx.Roles.SingleAsync(r => r.RoleName == "Executor"));
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = _db.CreateContext())
        {
            ctx.Users.Remove(await ctx.Users.SingleAsync(x => x.UserId == user.UserId));
            await _db.CreateUnitOfWork(ctx).SaveChangesAsync();
        }

        await using var read = _db.CreateContext();
        Assert.False(await read.Users.AnyAsync(u => u.UserId == user.UserId));
        Assert.False(await read.Authentications.AnyAsync(a => a.UserId == user.UserId));
        Assert.False(await read.TwoFactorAuths.AnyAsync(a => a.UserId == user.UserId));
        Assert.False(await read.RefreshTokens.AnyAsync(a => a.UserId == user.UserId));
        var links = await read.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM \"USER_ROLES\" WHERE \"UserId\" = {user.UserId}").SingleAsync();
        Assert.Equal(0, links);
        Assert.True(await read.Roles.AnyAsync(r => r.RoleName == "Executor"));
    }

    [Fact]
    public async Task I9_DeletingUserCascadesButStillBlockedWhenTheyAlsoOwnData()
    {
        var vault = await _g.VaultAsync();
        await _g.SaveAsync(GraphBuilder.NewAuthentication(vault.OwnerId));
        await AssertDeleteBlockedAsync(c => c.Users.SingleAsync(u => u.UserId == vault.OwnerId));

        await using var read = _db.CreateContext();
        Assert.True(await read.Authentications.AnyAsync(a => a.UserId == vault.OwnerId), "cascade must be rolled back with the failed delete");
    }
}
