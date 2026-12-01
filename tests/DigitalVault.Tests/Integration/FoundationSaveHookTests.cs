using System.Reflection;
using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Exceptions;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>I10-I13: concurrency stamps, timestamp hook with a fixed clock, append-only AuditLog, UTC handling.</summary>
public sealed class FoundationSaveHookTests : IClassFixture<PostgresFixture>
{
    private static readonly DateTime Now1 = new(2026, 3, 1, 8, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime Now2 = new(2026, 3, 2, 9, 45, 0, DateTimeKind.Utc);

    private readonly PostgresFixture _db;
    private readonly GraphBuilder _g;

    public FoundationSaveHookTests(PostgresFixture db)
    {
        _db = db;
        _g = new GraphBuilder(() => db.CreateContext());
    }

    private static string Chain(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            parts.Add(e.Message);
        }

        return string.Join(" | ", parts);
    }

    private static void Touch(TestDbContext ctx, IHasConcurrencyStamp entity) =>
        typeof(AppDbContext).GetMethod("TouchConcurrency", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            .Invoke(ctx, [entity]);

    // ---------------- I10 concurrency ----------------

    [Fact]
    public async Task I10_StampIsAssignedOnInsert_AndPersisted()
    {
        var vault = await _g.VaultAsync();
        Assert.NotEqual(Guid.Empty, vault.ConcurrencyStamp);
        await using var read = _db.CreateContext();
        Assert.Equal(vault.ConcurrencyStamp, (await read.DigitalVaults.AsNoTracking().SingleAsync(v => v.VaultId == vault.VaultId)).ConcurrencyStamp);
    }

    [Fact]
    public async Task I10_ExplicitStampOnInsert_IsPreserved()
    {
        var owner = await _g.UserAsync();
        var stamp = Guid.NewGuid();
        var v = GraphBuilder.NewVault(owner.UserId);
        v.ConcurrencyStamp = stamp;
        await _g.SaveAsync(v);
        Assert.Equal(stamp, v.ConcurrencyStamp);
    }

    [Fact]
    public async Task I10_StampIsRegeneratedOnEveryModifyingSave_NotWhenNothingChanged()
    {
        var vault = await _g.VaultAsync();
        await using var ctx = _db.CreateContext();
        var v = await ctx.DigitalVaults.SingleAsync(x => x.VaultId == vault.VaultId);
        var s0 = v.ConcurrencyStamp;

        await ctx.SaveChangesAsync();
        Assert.Equal(s0, v.ConcurrencyStamp);

        v.VaultName = "renamed 1";
        await ctx.SaveChangesAsync();
        var s1 = v.ConcurrencyStamp;
        Assert.NotEqual(s0, s1);

        v.VaultName = "renamed 2";
        await ctx.SaveChangesAsync();
        Assert.NotEqual(s1, v.ConcurrencyStamp);

        await using var read = _db.CreateContext();
        Assert.Equal(v.ConcurrencyStamp, (await read.DigitalVaults.AsNoTracking().SingleAsync(x => x.VaultId == vault.VaultId)).ConcurrencyStamp);
    }

    [Fact]
    public async Task I10_TwoWritersChangingSameRow_SecondOneGetsConcurrencyException_AndFirstWriteSurvives()
    {
        var vault = await _g.VaultAsync();
        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        var va = await a.DigitalVaults.SingleAsync(x => x.VaultId == vault.VaultId);
        var vb = await b.DigitalVaults.SingleAsync(x => x.VaultId == vault.VaultId);

        va.VaultName = "writer A";
        await _db.CreateUnitOfWork(a).SaveChangesAsync();

        vb.VaultName = "writer B";
        await Assert.ThrowsAsync<DataConcurrencyException>(() => _db.CreateUnitOfWork(b).SaveChangesAsync());

        await using var read = _db.CreateContext();
        Assert.Equal("writer A", (await read.DigitalVaults.AsNoTracking().SingleAsync(x => x.VaultId == vault.VaultId)).VaultName);
    }

    [Fact]
    public async Task I10_StaleClientVersionAsOriginalValue_IsRejected_CurrentVersionAccepted()
    {
        var vault = await _g.VaultAsync();
        var stale = vault.ConcurrencyStamp;

        await using (var first = _db.CreateContext())
        {
            var v = await first.DigitalVaults.SingleAsync(x => x.VaultId == vault.VaultId);
            v.VaultName = "newer";
            await first.SaveChangesAsync();
        }

        await using (var second = _db.CreateContext())
        {
            var v = await second.DigitalVaults.SingleAsync(x => x.VaultId == vault.VaultId);
            second.Entry(v).Property(x => x.ConcurrencyStamp).OriginalValue = stale;
            v.VaultName = "from stale client";
            await Assert.ThrowsAsync<DataConcurrencyException>(() => _db.CreateUnitOfWork(second).SaveChangesAsync());
        }

        await using (var third = _db.CreateContext())
        {
            var v = await third.DigitalVaults.SingleAsync(x => x.VaultId == vault.VaultId);
            third.Entry(v).Property(x => x.ConcurrencyStamp).OriginalValue = v.ConcurrencyStamp;
            v.VaultName = "from current client";
            await _db.CreateUnitOfWork(third).SaveChangesAsync();
        }
    }

    [Fact]
    public async Task I10_TouchParent_ChildOnlyChangeInvalidatesStaleParentWriter()
    {
        var (_, _, asset) = await _g.AssetGraphAsync();
        var ben1 = await _g.UserAsync();
        var ben2 = await _g.UserAsync();

        // Writer B reads the parent aggregate first.
        await using var b = _db.CreateContext();
        var assetB = await b.DigitalAssets.SingleAsync(x => x.AssetId == asset.AssetId);

        // Writer A adds an allocation (child) and touches the parent so the allocation total is protected.
        await using (var a = _db.CreateContext())
        {
            var assetA = await a.DigitalAssets.SingleAsync(x => x.AssetId == asset.AssetId);
            a.BeneficiaryAssignments.Add(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben1.UserId, 60));
            Touch(a, assetA);
            await _db.CreateUnitOfWork(a).SaveChangesAsync();
            Assert.NotEqual(asset.ConcurrencyStamp, assetA.ConcurrencyStamp);
        }

        // Writer B (stale parent) adds its own allocation and touches the parent -> must fail.
        b.BeneficiaryAssignments.Add(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben2.UserId, 60));
        Touch(b, assetB);
        await Assert.ThrowsAsync<DataConcurrencyException>(() => _db.CreateUnitOfWork(b).SaveChangesAsync());

        await using var read = _db.CreateContext();
        Assert.Equal(1, await read.BeneficiaryAssignments.CountAsync(x => x.AssetId == asset.AssetId));
    }

    [Fact]
    public async Task I10_WithoutTouch_ChildOnlyChangeDoesNotChangeParentStamp()
    {
        var (_, _, asset) = await _g.AssetGraphAsync();
        var ben = await _g.UserAsync();
        await using (var a = _db.CreateContext())
        {
            a.BeneficiaryAssignments.Add(GraphBuilder.NewBeneficiaryAssignment(asset.AssetId, ben.UserId, 60));
            await a.SaveChangesAsync();
        }

        await using var read = _db.CreateContext();
        Assert.Equal(asset.ConcurrencyStamp, (await read.DigitalAssets.AsNoTracking().SingleAsync(x => x.AssetId == asset.AssetId)).ConcurrencyStamp);
    }

    [Fact]
    public async Task I10_DeleteWithStaleStamp_IsRejected()
    {
        var user = await _g.UserAsync();
        var auth = await _g.SaveAsync(GraphBuilder.NewAuthentication(user.UserId));

        await using var stale = _db.CreateContext();
        var staleRow = await stale.Authentications.SingleAsync(x => x.AuthId == auth.AuthId);

        await using (var writer = _db.CreateContext())
        {
            var row = await writer.Authentications.SingleAsync(x => x.AuthId == auth.AuthId);
            row.FailedLoginCount = 1;
            await writer.SaveChangesAsync();
        }

        stale.Remove(staleRow);
        await Assert.ThrowsAsync<DataConcurrencyException>(() => _db.CreateUnitOfWork(stale).SaveChangesAsync());
    }

    [Fact]
    public async Task I10_RefreshTokenRotationRace_SecondRevokeIsRejected()
    {
        var user = await _g.UserAsync();
        var token = await _g.SaveAsync(GraphBuilder.NewRefreshToken(user.UserId));
        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        var ta = await a.RefreshTokens.SingleAsync(x => x.Id == token.Id);
        var tb = await b.RefreshTokens.SingleAsync(x => x.Id == token.Id);

        ta.RevokedAt = GraphBuilder.T0;
        ta.RevokedReason = RefreshTokenRevokedReason.Rotated;
        await _db.CreateUnitOfWork(a).SaveChangesAsync();

        tb.RevokedAt = GraphBuilder.T0;
        tb.RevokedReason = RefreshTokenRevokedReason.Logout;
        await Assert.ThrowsAsync<DataConcurrencyException>(() => _db.CreateUnitOfWork(b).SaveChangesAsync());
    }

    // ---------------- I11 timestamps via fixed TimeProvider ----------------

    [Fact]
    public async Task I11_Insert_SetsCreatedAndUpdatedFromClock()
    {
        var clock = new FixedTimeProvider(Now1);
        var user = GraphBuilder.NewUser();
        await using (var ctx = _db.CreateContext(clock))
        {
            ctx.Users.Add(user);
            await ctx.SaveChangesAsync();
        }

        Assert.Equal(Now1, user.CreatedAt);
        Assert.Equal(Now1, user.UpdatedAt);
        await using var read = _db.CreateContext();
        var back = await read.Users.AsNoTracking().SingleAsync(u => u.UserId == user.UserId);
        Assert.Equal(Now1, back.CreatedAt);
        Assert.Equal(Now1, back.UpdatedAt);
        Assert.Equal(DateTimeKind.Utc, back.CreatedAt.Kind);
    }

    [Fact]
    public async Task I11_Insert_WithExplicitCreatedAt_KeepsItAndDefaultsUpdatedAtToIt()
    {
        var clock = new FixedTimeProvider(Now2);
        var user = GraphBuilder.NewUser();
        user.CreatedAt = Now1;
        await using var ctx = _db.CreateContext(clock);
        ctx.Users.Add(user);
        await ctx.SaveChangesAsync();
        Assert.Equal(Now1, user.CreatedAt);
        Assert.Equal(Now1, user.UpdatedAt);
    }

    [Fact]
    public async Task I11_Insert_WithExplicitUpdatedAt_KeepsIt()
    {
        var clock = new FixedTimeProvider(Now1);
        var user = GraphBuilder.NewUser();
        user.UpdatedAt = Now2;
        await using var ctx = _db.CreateContext(clock);
        ctx.Users.Add(user);
        await ctx.SaveChangesAsync();
        Assert.Equal(Now1, user.CreatedAt);
        Assert.Equal(Now2, user.UpdatedAt);
    }

    [Fact]
    public async Task I11_Update_BumpsUpdatedAtOnly_NotCreatedAt_AndUnchangedEntityIsUntouched()
    {
        var clock = new FixedTimeProvider(Now1);
        var user = GraphBuilder.NewUser();
        await using (var ctx = _db.CreateContext(clock))
        {
            ctx.Users.Add(user);
            await ctx.SaveChangesAsync();
        }

        clock.Set(Now2);
        await using (var ctx = _db.CreateContext(clock))
        {
            var u = await ctx.Users.SingleAsync(x => x.UserId == user.UserId);
            await ctx.SaveChangesAsync();
            Assert.Equal(Now1, u.UpdatedAt);

            u.FullName = "Changed";
            await ctx.SaveChangesAsync();
            Assert.Equal(Now2, u.UpdatedAt);
            Assert.Equal(Now1, u.CreatedAt);
        }

        await using var read = _db.CreateContext();
        var back = await read.Users.AsNoTracking().SingleAsync(x => x.UserId == user.UserId);
        Assert.Equal(Now1, back.CreatedAt);
        Assert.Equal(Now2, back.UpdatedAt);
    }

    [Fact]
    public async Task I11_Update_WithExplicitlyModifiedUpdatedAt_KeepsCallerValue()
    {
        var clock = new FixedTimeProvider(Now1);
        var user = await _g.UserAsync();
        await using var ctx = _db.CreateContext(clock);
        var u = await ctx.Users.SingleAsync(x => x.UserId == user.UserId);
        u.UpdatedAt = Now2.AddDays(10);
        await ctx.SaveChangesAsync();
        Assert.Equal(Now2.AddDays(10), u.UpdatedAt);
    }

    [Fact]
    public async Task I11_ModifyingCreatedAt_IsRejected_AndNothingWritten()
    {
        var user = await _g.UserAsync();
        await using var ctx = _db.CreateContext(new FixedTimeProvider(Now1));
        var u = await ctx.Users.SingleAsync(x => x.UserId == user.UserId);
        var originalCreated = u.CreatedAt;
        u.CreatedAt = originalCreated.AddDays(-1);
        u.FullName = "should not persist";
        await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());

        await using var read = _db.CreateContext();
        var back = await read.Users.AsNoTracking().SingleAsync(x => x.UserId == user.UserId);
        Assert.Equal(originalCreated, back.CreatedAt);
        Assert.NotEqual("should not persist", back.FullName);
    }

    [Fact]
    public async Task I11_CreatedOnlyEntities_GetCreatedAtFromClock()
    {
        var clock = new FixedTimeProvider(Now1);
        var (_, _, asset) = await _g.AssetGraphAsync();
        var user = await _g.UserAsync();
        var key = GraphBuilder.NewEncryptionKey(asset.AssetId);
        var token = GraphBuilder.NewRefreshToken(user.UserId);
        await using var ctx = _db.CreateContext(clock);
        ctx.Add(key);
        ctx.Add(token);
        await ctx.SaveChangesAsync();
        Assert.Equal(Now1, key.CreatedAt);
        Assert.Equal(Now1, token.CreatedAt);
    }

    [Fact]
    public void I11_SynchronousSaveChanges_AlsoRunsTheHook()
    {
        var clock = new FixedTimeProvider(Now1);
        var user = GraphBuilder.NewUser();
        using var ctx = _db.CreateContext(clock);
        ctx.Users.Add(user);
        ctx.SaveChanges();
        Assert.Equal(Now1, user.CreatedAt);
        Assert.Equal(Now1, user.UpdatedAt);

        var owner = ctx.Users.Single(u => u.UserId == user.UserId);
        var vault = GraphBuilder.NewVault(owner.UserId);
        ctx.Add(vault);
        ctx.SaveChanges();
        Assert.NotEqual(Guid.Empty, vault.ConcurrencyStamp);
    }

    [Fact]
    public async Task I11_RequiredDateTimeLeftUnset_Throws_AndNothingIsWritten()
    {
        var (owner, _, asset) = await _g.AssetGraphAsync();
        var doc = GraphBuilder.NewAssetDocument(asset.AssetId, owner.UserId);
        doc.UploadedAt = default;
        var sibling = GraphBuilder.NewUser();

        await using var ctx = _db.CreateContext(new FixedTimeProvider(Now1));
        ctx.Add(sibling);
        ctx.Add(doc);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
        Assert.Contains("UploadedAt", ex.Message);
        Assert.Contains("not set", ex.Message);

        await using var read = _db.CreateContext();
        Assert.False(await read.Users.AnyAsync(u => u.Email == sibling.Email));
        Assert.False(await read.AssetDocuments.AnyAsync(d => d.StoragePath == doc.StoragePath));
    }

    [Fact]
    public async Task I11_AuditLogTimestampUnset_IsSetFromClock()
    {
        var log = GraphBuilder.NewAuditLog();
        log.Timestamp = default;
        await using var ctx = _db.CreateContext(new FixedTimeProvider(Now1));
        ctx.Add(log);
        await ctx.SaveChangesAsync();
        Assert.Equal(Now1, log.Timestamp);
    }

    [Fact]
    public async Task I11_AddedEntityWithEmptyNonKeyGuid_Throws_AndNothingWritten()
    {
        var user = await _g.UserAsync();
        var token = GraphBuilder.NewRefreshToken(user.UserId);
        token.FamilyId = Guid.Empty;
        await using var ctx = _db.CreateContext();
        ctx.Add(token);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
        Assert.Contains("FamilyId", ex.Message);

        await using var read = _db.CreateContext();
        Assert.False(await read.RefreshTokens.AnyAsync(t => t.TokenHash == token.TokenHash));
    }

    [Fact]
    public async Task I11_NullableDateTimes_MayStayUnset()
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var ea = await _g.SaveAsync(GraphBuilder.NewExecutorAssignment(vault.VaultId, executor.UserId));
        Assert.Null(ea.RespondedAt);
        Assert.Null(ea.EndedAt);
    }

    // ---------------- I12 AuditLog append-only ----------------

    [Fact]
    public async Task I12_AuditLog_CanBeInserted()
    {
        var log = await _g.SaveAsync(GraphBuilder.NewAuditLog());
        await using var read = _db.CreateContext();
        Assert.Equal("TestAction", (await read.AuditLogs.AsNoTracking().SingleAsync(l => l.LogId == log.LogId)).Action);
    }

    [Fact]
    public async Task I12_ModifyingAuditLog_Throws_AndNothingInTheSameSaveIsWritten()
    {
        var log = await _g.SaveAsync(GraphBuilder.NewAuditLog());
        var sibling = GraphBuilder.NewUser();

        await using var ctx = _db.CreateContext();
        var tracked = await ctx.AuditLogs.SingleAsync(l => l.LogId == log.LogId);
        tracked.Action = "Tampered";
        ctx.Users.Add(sibling);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
        Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);

        await using var read = _db.CreateContext();
        Assert.Equal("TestAction", (await read.AuditLogs.AsNoTracking().SingleAsync(l => l.LogId == log.LogId)).Action);
        Assert.False(await read.Users.AnyAsync(u => u.Email == sibling.Email));
        Assert.Equal(0, sibling.UserId);
    }

    [Fact]
    public async Task I12_DeletingAuditLog_Throws_AndRowRemains()
    {
        var log = await _g.SaveAsync(GraphBuilder.NewAuditLog());
        await using var ctx = _db.CreateContext();
        ctx.AuditLogs.Remove(await ctx.AuditLogs.SingleAsync(l => l.LogId == log.LogId));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
        Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);

        await using var read = _db.CreateContext();
        Assert.True(await read.AuditLogs.AnyAsync(l => l.LogId == log.LogId));
    }

    [Fact]
    public async Task I12_AuditLogViaUnitOfWorkTransaction_ModifyThrowsAndRollsBackSiblings()
    {
        var log = await _g.SaveAsync(GraphBuilder.NewAuditLog());
        var sibling = GraphBuilder.NewUser();
        await using var ctx = _db.CreateContext();
        var uow = _db.CreateUnitOfWork(ctx);
        await Assert.ThrowsAsync<InvalidOperationException>(() => uow.ExecuteInTransactionAsync(async ct =>
        {
            ctx.Users.Add(sibling);
            var tracked = await ctx.AuditLogs.SingleAsync(l => l.LogId == log.LogId, ct);
            tracked.Result = "Failure";
        }));

        await using var read = _db.CreateContext();
        Assert.False(await read.Users.AnyAsync(u => u.Email == sibling.Email));
        Assert.Equal("Success", (await read.AuditLogs.AsNoTracking().SingleAsync(l => l.LogId == log.LogId)).Result);
    }

    // ---------------- I13 UTC ----------------

    [Fact]
    public async Task I13_ValuesReadBack_HaveKindUtc_IncludingNullable()
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var ea = GraphBuilder.NewExecutorAssignment(vault.VaultId, executor.UserId);
        ea.RespondedAt = Now1;
        await _g.SaveAsync(ea);

        await using var read = _db.CreateContext();
        var back = await read.ExecutorAssignments.AsNoTracking().SingleAsync(x => x.ExecutorAssignmentId == ea.ExecutorAssignmentId);
        Assert.Equal(DateTimeKind.Utc, back.AssignedAt.Kind);
        Assert.Equal(DateTimeKind.Utc, back.RespondedAt!.Value.Kind);
        Assert.Equal(Now1, back.RespondedAt);
        Assert.Null(back.EndedAt);
    }

    [Fact]
    public async Task I13_UnspecifiedKind_IsTreatedAsUtc()
    {
        var ea = await ExecutorAssignmentAsync(e => e.RespondedAt = DateTime.SpecifyKind(Now1, DateTimeKind.Unspecified));
        await using var read = _db.CreateContext();
        var back = await read.ExecutorAssignments.AsNoTracking().SingleAsync(x => x.ExecutorAssignmentId == ea.ExecutorAssignmentId);
        Assert.Equal(Now1, back.RespondedAt);
        Assert.Equal(DateTimeKind.Utc, back.RespondedAt!.Value.Kind);
    }

    [Fact]
    public async Task I13_LocalKind_IsRejected_NonNullable_NothingWritten()
    {
        var user = GraphBuilder.NewUser();
        user.CreatedAt = DateTime.SpecifyKind(Now1, DateTimeKind.Local);
        await using var ctx = _db.CreateContext();
        ctx.Add(user);
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => ctx.SaveChangesAsync());
        Assert.Contains("Local", Chain(ex));

        await using var read = _db.CreateContext();
        Assert.False(await read.Users.AnyAsync(u => u.Email == user.Email));
    }

    [Fact]
    public async Task I13_LocalKind_IsRejected_Nullable()
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var ea = GraphBuilder.NewExecutorAssignment(vault.VaultId, executor.UserId);
        ea.EndedAt = DateTime.SpecifyKind(Now1, DateTimeKind.Local);
        await using var ctx = _db.CreateContext();
        ctx.Add(ea);
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => ctx.SaveChangesAsync());
        Assert.Contains("Local", Chain(ex));
    }

    private async Task<ExecutorAssignment> ExecutorAssignmentAsync(Action<ExecutorAssignment> configure)
    {
        var owner = await _g.UserAsync();
        var executor = await _g.UserAsync();
        var vault = await _g.SaveAsync(GraphBuilder.NewVault(owner.UserId));
        var ea = GraphBuilder.NewExecutorAssignment(vault.VaultId, executor.UserId);
        configure(ea);
        return await _g.SaveAsync(ea);
    }
}
